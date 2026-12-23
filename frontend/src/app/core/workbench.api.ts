import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpEvent, HttpParams } from '@angular/common/http';
import { Observable, shareReplay, tap } from 'rxjs';
import { API_BASE } from './api-base';
import { Session } from './session';
import {
  AuditEntry,
  Capability,
  CapabilityAccess,
  DocumentFormats,
  DocumentSummary,
  UploadResult,
  ChatResult,
  ChatTurn,
  GroundedAnswer,
  PendingApproval,
  PolicyRule,
  StartedWorkflow,
  UsageToday,
  WorkflowDefinition,
  WorkflowRun,
  WorkflowRunSummary,
} from './api.types';

/**
 * The single place this UI talks to the API.
 *
 * One class rather than one service per feature: the surface is a dozen calls, and splitting it
 * would spread the base paths across files without making anything easier to change.
 */
@Injectable({ providedIn: 'root' })
export class WorkbenchApi {
  /** See documentFormats. Static for the life of the page, so fetched once. */
  private formats?: Observable<DocumentFormats>;

  private readonly session = inject(Session);
  private readonly cache = new Map<string, Observable<unknown>>();
  private cacheOwner: string | null = null;

  constructor(private readonly http: HttpClient) {}

  /**
   * One request per URL per signed-in identity, for answers that do not change while someone works.
   * Screens ask for these again on every visit, and each repeat counts against the rate limit.
   * A failure is not kept: shareReplay starts again on the next subscribe.
   */
  private once<T>(url: string): Observable<T> {
    if (this.session.bearer() !== this.cacheOwner) {
      this.cache.clear();
      this.cacheOwner = this.session.bearer();
    }

    let response = this.cache.get(url) as Observable<T> | undefined;

    if (!response) {
      response = this.http.get<T>(url).pipe(shareReplay({ bufferSize: 1, refCount: false }));
      this.cache.set(url, response);
    }

    return response;
  }

  // ---- Chat ----------------------------------------------------------------

  /**
   * Sends a message with the turns that preceded it.
   *
   * History is passed on every call rather than held server-side, which keeps the API stateless -
   * any instance can serve any turn, and there is no conversation to expire or clean up. The
   * caller is responsible for bounding it; see Conversation.history().
   */
  chat(message: string, history: ChatTurn[] = []): Observable<ChatResult> {
    return this.http.post<ChatResult>(`${API_BASE}/api/chat`, { message, history });
  }

  // ---- Knowledge -----------------------------------------------------------

  ask(question: string): Observable<GroundedAnswer> {
    return this.http.post<GroundedAnswer>(`${API_BASE}/api/knowledge/ask`, { question });
  }

  indexDocument(name: string, content: string): Observable<unknown> {
    return this.http.post(`${API_BASE}/api/knowledge/index`, { name, content });
  }

  // ---- Documents -----------------------------------------------------------

  /** What the server will accept. Asked rather than assumed, so the two cannot disagree. */
  /**
   * What may be uploaded, and the limits.
   *
   * Cached for the life of the page, because the answer cannot change while it is open: the
   * endpoint reads a parser registry and a constant, touching no database and no tenant. It was
   * being fetched again on every visit to Knowledge, which is a request that can only ever return
   * what the caller already had.
   *
   * shareReplay without refCount, so the value survives the last subscriber unsubscribing -
   * navigating away and back is exactly that case, and a refCount cache would refetch each time,
   * which is the behaviour being fixed.
   */
  documentFormats(): Observable<DocumentFormats> {
    this.formats ??= this.http
      .get<DocumentFormats>(`${API_BASE}/api/documents/formats`)
      .pipe(shareReplay({ bufferSize: 1, refCount: false }));

    return this.formats;
  }

  documents(): Observable<{ documents: DocumentSummary[] }> {
    return this.http.get<{ documents: DocumentSummary[] }>(`${API_BASE}/api/documents`);
  }

  /**
   * Uploads a file, reporting progress as it goes.
   *
   * reportProgress with observe: 'events' is what makes a real progress bar possible - without
   * it the browser has already sent the whole file before anything is observable, and a "progress"
   * bar would be an animation pretending to measure something.
   */
  uploadDocument(file: File): Observable<HttpEvent<UploadResult>> {
    const form = new FormData();
    form.append('file', file, file.name);

    return this.http.post<UploadResult>(`${API_BASE}/api/documents`, form, {
      reportProgress: true,
      observe: 'events',
    });
  }

  // ---- Workflows -----------------------------------------------------------

  startWorkflow(input: string, workflow?: string): Observable<StartedWorkflow> {
    return this.http.post<StartedWorkflow>(`${API_BASE}/api/workflows`, { input, workflow });
  }

  /**
   * The workflows this caller may start.
   *
   * Asked rather than listed in the UI. The previous hard-coded list had already drifted - the
   * deep-research workflow shipped and worked but never appeared, because adding it meant
   * remembering to edit a dropdown in a different project.
   */
  /**
   * Recent runs for the tenant.
   *
   * @param status "active" for anything still going, a WorkflowStatus name to filter, or nothing.
   */
  workflowRuns(status?: string, limit = 25): Observable<{ runs: WorkflowRunSummary[] }> {
    let params = new HttpParams().set('limit', limit);

    if (status) {
      params = params.set('status', status);
    }

    return this.http.get<{ runs: WorkflowRunSummary[] }>(`${API_BASE}/api/workflows`, { params });
  }

  workflowDefinitions(): Observable<{ workflows: WorkflowDefinition[] }> {
    return this.once(`${API_BASE}/api/workflows/definitions`);
  }

  workflow(id: string): Observable<WorkflowRun> {
    return this.http.get<WorkflowRun>(`${API_BASE}/api/workflows/${id}`);
  }

  cancelWorkflow(id: string): Observable<unknown> {
    return this.http.post(`${API_BASE}/api/workflows/${id}/cancel`, {});
  }

  // ---- Approvals -----------------------------------------------------------

  approvals(): Observable<{ approvals: PendingApproval[] }> {
    return this.http.get<{ approvals: PendingApproval[] }>(`${API_BASE}/api/approvals`);
  }

  /**
   * Approves a pending action, or - with `argumentsJson` - corrects its arguments first.
   *
   * Sending arguments does not approve anything. The server replaces them, recalculates how many
   * approvals the corrected action needs, and discards every approval already given, because those
   * were agreement to the previous arguments.
   */
  approve(workflowId: string, reason: string, argumentsJson?: string): Observable<unknown> {
    return this.http.post(`${API_BASE}/api/workflows/${workflowId}/approve`, {
      reason,
      ...(argumentsJson ? { arguments: argumentsJson } : {}),
    });
  }

  reject(workflowId: string, reason: string): Observable<unknown> {
    return this.http.post(`${API_BASE}/api/workflows/${workflowId}/reject`, { reason });
  }

  // ---- Capabilities and audit ---------------------------------------------

  capabilities(): Observable<Capability[]> {
    return this.once(`${API_BASE}/api/capabilities`);
  }

  /** Every registered capability, this tenant's policy for it, and what each role holds. */
  capabilityAccess(): Observable<CapabilityAccess> {
    return this.http.get<CapabilityAccess>(`${API_BASE}/api/capabilities/policies`);
  }

  /**
   * Replaces a capability's policy.
   *
   * `rules` is always sent, never omitted. The endpoint treats an absent list as "no rules", so a
   * caller that left it out while toggling availability would silently delete the tenant's rules -
   * which is exactly what this method used to do.
   */
  updateCapabilityPolicy(
    name: string,
    enabled: boolean,
    allowedRoles: string[],
    rules: PolicyRule[],
  ): Observable<unknown> {
    const url = `${API_BASE}/api/capabilities/policies/${encodeURIComponent(name)}`;

    // A policy change alters what the cached lists should say.
    return this.http
      .put(url, { enabled, allowedRoles, rules })
      .pipe(tap(() => this.cache.clear()));
  }

  /** Today's tokens and spend, from the same store the quota guard decides on. */
  usageToday(): Observable<UsageToday> {
    return this.http.get<UsageToday>(`${API_BASE}/api/usage/today`);
  }

  audit(correlationId?: string): Observable<{ entries: AuditEntry[] }> {
    // Without a correlation id this feeds the usage console, which needs more than the default 50.
    const params = correlationId
      ? new HttpParams().set('correlationId', correlationId)
      : new HttpParams().set('limit', 200);
    return this.http.get<{ entries: AuditEntry[] }>(`${API_BASE}/api/audit`, { params });
  }

  // ---- Health --------------------------------------------------------------

  health(): Observable<string> {
    return this.http.get(`${API_BASE}/health/ready`, { responseType: 'text' });
  }
}
