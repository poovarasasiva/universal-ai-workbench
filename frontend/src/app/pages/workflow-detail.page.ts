import { Component, OnDestroy, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../core/workbench.api';
import { AuditEntry, ProblemDetails, WorkflowRun } from '../core/api.types';
import { toProblem } from '../core/conversation';

/**
 * One workflow run.
 *
 * The timeline shows the actor, the step name, its outcome and how long it took. It deliberately
 * does not show model reasoning - the response contract excludes it, so there is nothing here to
 * render even if someone wanted it.
 *
 * Polling is deliberately unhurried. Status reads are cheap and use a separate rate-limit budget
 * from starting a run, but a 500ms poll on a five-minute job is thousands of pointless requests
 * to watch a number that changes four times.
 */
@Component({
  selector: 'app-workflow-detail',
  imports: [RouterLink],
  template: `
    <a routerLink="/workflows" class="dim" style="font-size:0.85rem">&larr; Workflows</a>

    @if (problem(); as failure) {
      <div class="notice error" style="margin-top:1rem">
        <strong>{{ failure.title }}</strong>
        <div>{{ failure.detail }}</div>
      </div>
    }

    @if (run(); as workflow) {
      <h1 style="margin-top:0.75rem">{{ workflow.workflow }}</h1>

      <div class="row" style="margin-bottom:1rem">
        <span class="badge" [class]="statusClass(workflow.status)">{{ workflow.status }}</span>

        @if (isActive(workflow.status)) {
          <span class="dim" style="font-size:0.85rem">
            {{ workflow.currentStep ?? 'starting' }}&hellip;
          </span>
          <button class="secondary" (click)="cancel()">Cancel</button>
        }
      </div>

      <div class="card">
        <div class="meta" style="margin:0;padding:0;border:none">
          <span>run <span class="mono">{{ workflow.workflowId }}</span></span>
          <span>correlation <span class="mono">{{ workflow.correlationId }}</span></span>
          @if (elapsed(workflow); as duration) {
            <span>{{ duration }}</span>
          }
        </div>
      </div>

      @if (workflow.status === 'WaitingForApproval') {
        <div class="notice">
          <strong>Waiting for approval.</strong>
          Nothing has been changed. The action is held until an authorised person decides.
          <div style="margin-top:0.5rem">
            <a routerLink="/approvals">Review it</a>
          </div>
        </div>
      }

      <h2>Steps</h2>
      <div class="card">
        @if (workflow.steps.length === 0) {
          <div class="empty">No steps recorded yet.</div>
        } @else {
          @for (step of workflow.steps; track step.sequence) {
            <div class="step">
              <div class="seq">{{ step.sequence }}</div>
              <div>
                <div class="actor">{{ step.actor }}</div>
                <div>{{ step.name }}</div>
                @if (step.summary) {
                  <div class="dim" style="font-size:0.86rem;margin-top:0.15rem">
                    {{ step.summary }}
                  </div>
                }
              </div>
              <div style="text-align:right">
                <span class="badge"
                      [class.ok]="step.status === 'completed'"
                      [class.danger]="step.status === 'failed'"
                      [class.running]="step.status === 'running'">
                  {{ step.status }}
                </span>
                @if (step.durationMs > 0) {
                  <div class="dim" style="font-size:0.78rem;margin-top:0.25rem">
                    {{ (step.durationMs / 1000).toFixed(1) }}s
                  </div>
                }
              </div>
            </div>
          }
        }
      </div>

      @if (workflow.result) {
        <h2>Result</h2>
        <div class="card">
          <div class="answer">{{ workflow.result }}</div>
        </div>
      }

      @if (workflow.error) {
        <div class="notice error">{{ workflow.error }}</div>
      }

      @if (tools().length > 0) {
        <h2>Capabilities called</h2>
        <div class="card">
          <table>
            <thead>
              <tr>
                <th>Capability</th>
                <th>Risk</th>
                <th>Outcome</th>
              </tr>
            </thead>
            <tbody>
              @for (entry of tools(); track entry.timestampUtc) {
                <tr>
                  <td class="mono">{{ entry.tool }}</td>
                  <td>{{ entry.risk }}</td>
                  <td>
                    <span class="badge"
                          [class.ok]="entry.result === 'succeeded'"
                          [class.danger]="entry.result === 'denied'"
                          [class.warn]="entry.result === 'approval_required'">
                      {{ entry.result }}
                    </span>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    } @else if (!problem()) {
      <div class="empty">Loading&hellip;</div>
    }
  `,
})
export class WorkflowDetailPage implements OnInit, OnDestroy {
  private readonly api = inject(WorkbenchApi);

  /** Bound from the route by withComponentInputBinding. */
  readonly id = input.required<string>();

  protected readonly run = signal<WorkflowRun | null>(null);
  protected readonly tools = signal<AuditEntry[]>([]);
  protected readonly problem = signal<ProblemDetails | null>(null);

  private timer: ReturnType<typeof setTimeout> | null = null;
  private stopped = false;

  ngOnInit(): void {
    void this.poll();
  }

  ngOnDestroy(): void {
    this.stopped = true;

    if (this.timer) {
      clearTimeout(this.timer);
    }
  }

  protected isActive(status: string): boolean {
    return status === 'Pending' || status === 'Running';
  }

  protected statusClass(status: string): string {
    switch (status) {
      case 'Completed':
        return 'ok';
      case 'Failed':
        return 'danger';
      case 'WaitingForApproval':
        return 'warn';
      case 'Running':
      case 'Pending':
        return 'running';
      default:
        return '';
    }
  }

  protected elapsed(run: WorkflowRun): string | null {
    // An abandoned run's completedAt is when reconciliation noticed it, not when the work stopped,
    // so there is no elapsed time to report. Returning null omits the field rather than guessing.
    if (!run.startedAt || run.abandoned) {
      return null;
    }

    const end = run.completedAt ? new Date(run.completedAt) : new Date();
    const seconds = Math.round((end.getTime() - new Date(run.startedAt).getTime()) / 1000);

    return seconds < 60 ? `${seconds}s` : `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
  }

  protected async cancel(): Promise<void> {
    try {
      await firstValueFrom(this.api.cancelWorkflow(this.id()));
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    }
  }

  private async poll(): Promise<void> {
    if (this.stopped) {
      return;
    }

    try {
      const run = await firstValueFrom(this.api.workflow(this.id()));
      this.run.set(run);
      this.problem.set(null);

      if (this.isActive(run.status)) {
        // Three seconds. Fast enough that the timeline feels live, slow enough that watching a
        // five-minute run is a hundred requests rather than several thousand.
        this.timer = setTimeout(() => void this.poll(), 3000);
        return;
      }

      // Terminal. Load the capability record once rather than on every poll.
      await this.loadTools(run.correlationId);
    } catch (error: unknown) {
      this.problem.set(toProblem(error));

      // Keep polling through a transient failure - the run is still going, and giving up here
      // would strand the page on an error while the work completes behind it.
      if (!this.stopped) {
        this.timer = setTimeout(() => void this.poll(), 5000);
      }
    }
  }

  private async loadTools(correlationId: string): Promise<void> {
    try {
      const audit = await firstValueFrom(this.api.audit(correlationId));
      this.tools.set(audit.entries.filter((entry) => entry.tool));
    } catch {
      // Needs admin.manage. Its absence is not an error worth showing here.
      this.tools.set([]);
    }
  }
}
