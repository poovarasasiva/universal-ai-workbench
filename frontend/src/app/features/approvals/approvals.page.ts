import { Component, OnInit, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { PendingApproval, ProblemDetails } from '../../core/api.types';
import { toProblem } from '../../core/conversation';
import { Session } from '../../core/session';

/**
 * The approval queue.
 *
 * The design rule for this screen: show the **exact arguments that will execute**, not a summary
 * of them. An approver should never have to trust a description of what is about to happen, and
 * the approval is bound to these arguments by hash - approving this cannot authorise anything
 * else.
 *
 * The stated reason comes from the model and is labelled as an unverified claim, because the
 * platform does not vouch for it.
 */
@Component({
  selector: 'app-approvals',
  imports: [FormsModule, RouterLink, DatePipe],
  template: `
    <h1>Approvals</h1>
    <p class="subtitle">
      Destructive actions stop here. Nothing in this queue has happened yet &mdash; each one is held
      until someone with the elevated grant decides.
    </p>

    @if (!session.has('highrisk.execute')) {
      <div class="notice">
        Your role may request a high-risk action but not authorise one. Approving needs
        <span class="mono">highrisk.execute</span>, which only Admin holds &mdash; someone who could
        not perform an action should not be able to permit it.
      </div>
    } @else {
      @if (problem(); as failure) {
        <div class="notice error">
          <strong>{{ failure.title }}</strong>
          <div>{{ failure.detail }}</div>
        </div>
      }

      <div class="row" style="margin-bottom:1rem">
        <button class="secondary" (click)="refresh()" [disabled]="busy()">
          {{ busy() ? 'Loading...' : 'Refresh' }}
        </button>
      </div>

      @if (approvals().length === 0) {
        <div class="card">
          <div class="empty">
            Nothing awaiting a decision.
            <div style="margin-top:0.5rem">
              <a routerLink="/workflows">Start an order-action run</a> to see one.
            </div>
          </div>
        </div>
      }

      @for (approval of approvals(); track approval.approvalId) {
        <div class="card">
          <div class="card-head">
            <div>
              <span class="mono" style="font-size:1rem">{{ approval.capabilityName }}</span>
              <span class="badge danger" style="margin-left:0.5rem">{{ approval.risk }}</span>
            </div>
            <span class="dim" style="font-size:0.82rem">
              requested by {{ approval.requestedBy }}
            </span>
          </div>

          <p class="dim" style="margin:0 0 0.75rem;font-size:0.9rem">
            {{ approval.expectedEffect }}
          </p>

          <label>Exactly what will run</label>
          <pre>{{ pretty(approval.arguments) }}</pre>
          <div class="dim" style="font-size:0.8rem;margin-bottom:0.85rem">
            The approval is bound to these arguments. Approving this cannot authorise a different
            order.
          </div>

          <label>Stated reason &mdash; an unverified claim by the model</label>
          <div class="citation" style="margin-bottom:0.85rem">
            {{ approval.rationale || 'No reason given.' }}
          </div>

          <div class="field">
            <label [attr.for]="'reason-' + approval.approvalId">Your decision note</label>
            <input
              [id]="'reason-' + approval.approvalId"
              [(ngModel)]="reasons[approval.approvalId]"
              placeholder="Confirmed with the customer by phone"
            />
          </div>

          <div class="row">
            <button
              (click)="decide(approval, true)"
              [disabled]="deciding() === approval.approvalId"
            >
              Approve and resume
            </button>
            <button
              class="danger"
              (click)="decide(approval, false)"
              [disabled]="deciding() === approval.approvalId"
            >
              Reject
            </button>
            <a
              class="dim"
              style="font-size:0.85rem"
              [routerLink]="['/workflows', approval.workflowExecutionId]"
            >
              View the run
            </a>
          </div>

          <div class="meta">
            <span>requested {{ approval.requestedAt | date: 'short' }}</span>
            <span>expires {{ approval.expiresAt | date: 'short' }}</span>
          </div>
        </div>
      }
    }
  `,
})
export class ApprovalsPage implements OnInit {
  private readonly api = inject(WorkbenchApi);
  protected readonly session = inject(Session);

  protected readonly approvals = signal<PendingApproval[]>([]);
  protected readonly busy = signal(false);
  protected readonly deciding = signal<string | null>(null);
  protected readonly problem = signal<ProblemDetails | null>(null);

  protected reasons: Record<string, string> = {};

  ngOnInit(): void {
    if (this.session.has('highrisk.execute')) {
      void this.refresh();
    }
  }

  protected async refresh(): Promise<void> {
    this.busy.set(true);
    this.problem.set(null);

    try {
      const result = await firstValueFrom(this.api.approvals());
      this.approvals.set(result.approvals);
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async decide(approval: PendingApproval, approve: boolean): Promise<void> {
    this.deciding.set(approval.approvalId);
    this.problem.set(null);

    const reason = this.reasons[approval.approvalId] ?? '';

    try {
      await firstValueFrom(
        approve
          ? this.api.approve(approval.workflowExecutionId, reason)
          : this.api.reject(approval.workflowExecutionId, reason),
      );

      // Removed locally rather than re-fetching: the decision has been recorded, and a refresh
      // would briefly show it again while the resumed run is re-queued.
      this.approvals.update((list) =>
        list.filter((item) => item.approvalId !== approval.approvalId),
      );
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.deciding.set(null);
    }
  }

  /** Formats the stored canonical arguments for reading without changing what they say. */
  protected pretty(json: string): string {
    try {
      return JSON.stringify(JSON.parse(json), null, 2);
    } catch {
      return json;
    }
  }
}
