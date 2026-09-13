import { Injectable } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { API_BASE } from './api-base';
import {
  AuditEntry,
  Capability,
  ChatResult,
  ChatTurn,
  GroundedAnswer,
  PendingApproval,
  StartedWorkflow,
  WorkflowRun,
} from './api.types';

/**
 * The single place this UI talks to the API.
 *
 * One class rather than one service per feature: the surface is a dozen calls, and splitting it
 * would spread the base paths across files without making anything easier to change.
 */
@Injectable({ providedIn: 'root' })
export class WorkbenchApi {
  constructor(private readonly http: HttpClient) {}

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

  // ---- Workflows -----------------------------------------------------------

  startWorkflow(input: string, workflow?: string): Observable<StartedWorkflow> {
    return this.http.post<StartedWorkflow>(`${API_BASE}/api/workflows`, { input, workflow });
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

  approve(workflowId: string, reason: string): Observable<unknown> {
    return this.http.post(`${API_BASE}/api/workflows/${workflowId}/approve`, { reason });
  }

  reject(workflowId: string, reason: string): Observable<unknown> {
    return this.http.post(`${API_BASE}/api/workflows/${workflowId}/reject`, { reason });
  }

  // ---- Capabilities and audit ---------------------------------------------

  capabilities(): Observable<Capability[]> {
    return this.http.get<Capability[]>(`${API_BASE}/api/capabilities`);
  }

  audit(correlationId?: string): Observable<{ entries: AuditEntry[] }> {
    const params = correlationId ? new HttpParams().set('correlationId', correlationId) : undefined;
    return this.http.get<{ entries: AuditEntry[] }>(`${API_BASE}/api/audit`, { params });
  }

  // ---- Health --------------------------------------------------------------

  health(): Observable<string> {
    return this.http.get(`${API_BASE}/health/ready`, { responseType: 'text' });
  }
}
