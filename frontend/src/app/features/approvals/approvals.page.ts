import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { PendingApproval, ProblemDetails } from '../../core/api.types';
import { isRetryable, toProblem } from '../../core/problem';
import { Session } from '../../core/session';
import { IconComponent } from '../../core/ui/icon';
import { PageHeaderComponent } from '../../core/ui/page-header';
import { EmptyStateComponent } from '../../core/ui/empty-state';
import { RiskIndicatorComponent } from '../capabilities/risk-indicator';

/**
 * The approval queue.
 *
 * The design rule for this screen: show the **exact arguments that will execute**, not a summary
 * of them. An approver should never have to trust a description of what is about to happen, and
 * the approval is bound to those arguments by hash - approving this cannot authorise anything
 * else. The stated reason comes from the model and is labelled as an unverified claim, because
 * the platform does not vouch for it.
 *
 * Two audiences, and they need different pages rather than the same page with a control hidden.
 * Someone who may decide needs the evidence and the buttons. Someone who may not needs to
 * understand why, and where to go instead - previously they got a title, a subtitle and one grey
 * line in an otherwise empty screen, which reads as a page that failed to load rather than a
 * boundary that was enforced.
 */
@Component({
  selector: 'app-approvals',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormsModule,
    RouterLink,
    DatePipe,
    IconComponent,
    PageHeaderComponent,
    EmptyStateComponent,
    RiskIndicatorComponent,
  ],
  template: `
    <app-page-header
      title="Approvals"
      subtitle="Destructive actions stop here. Nothing in this queue has happened yet — each one is held until someone with the elevated grant decides."
    >
      @if (canDecide()) {
        <button
          class="subtle small icon-only"
          (click)="refresh()"
          [disabled]="busy()"
          aria-label="Refresh"
          title="Refresh"
        >
          <app-icon name="refresh" [size]="14" [class.spin]="busy()" />
        </button>
      }
    </app-page-header>

    @if (!canDecide()) {
      <!--
        The page for someone who may not approve.

        It explains the rule, names who can, and offers the thing they can actually do. The queue
        itself is not shown, and that is the server's decision rather than this screen's: the
        listing endpoint refuses without highrisk.execute, because the queue contains the exact
        arguments of pending destructive actions.
      -->
      <div class="card explain">
        <div class="explain-head">
          <span class="glyph"><app-icon name="guardrail" [size]="20" /></span>
          <div>
            <h2>Your role may request a high-risk action, but not authorise one</h2>
            <p>
              Approving needs the <span class="mono">highrisk.execute</span> permission, which only
              Admin holds. Someone who could not perform an action should not be able to permit it —
              otherwise the approval gate becomes a way around the permission it exists to
              reinforce.
            </p>
          </div>
        </div>

        <div class="steps">
          <div class="step-row">
            <span class="num">1</span>
            <div>
              <strong>You start a run that needs approval</strong>
              <p>A cancellation, for example. The run pauses before anything is changed.</p>
            </div>
          </div>
          <div class="step-row">
            <span class="num">2</span>
            <div>
              <strong>An Admin sees it here</strong>
              <p>
                With the exact arguments that will execute, your stated reason, and the risk level.
              </p>
            </div>
          </div>
          <div class="step-row">
            <span class="num">3</span>
            <div>
              <strong>The run resumes, or stops</strong>
              <p>Either way the decision and its reason are written to the audit trail.</p>
            </div>
          </div>
        </div>

        <div class="explain-actions">
          <a class="go" routerLink="/workflows">
            <app-icon name="workflows" [size]="14" />
            See your runs and their status
          </a>
          <span class="dim">A run waiting on a decision shows as “Waiting for approval”.</span>
        </div>
      </div>
    } @else {
      @if (problem(); as failure) {
        <div class="notice error">
          <app-icon name="failed" [size]="14" />
          <div>
            <strong>{{ failure.title }}</strong>
            <div>{{ failure.detail }}</div>
            @if (isRetryable(failure)) {
              <button class="secondary small retry" (click)="refresh()" [disabled]="busy()">
                <app-icon name="refresh" [size]="13" [class.spin]="busy()" />
                Try again
              </button>
            }
          </div>
        </div>
      }

      @if (approvals().length === 0 && !problem()) {
        <!-- Only when the queue genuinely loaded empty. "Nothing awaiting a decision" after a
             failed request tells an approver there is nothing to do, which is the one thing this
             screen must never say wrongly. -->
        <app-empty-state
          icon="approved"
          title="Nothing awaiting a decision"
          detail="High-risk actions pause here before they run. When one is waiting, it appears with the exact arguments it would execute."
        >
          <a class="go" routerLink="/workflows">
            <app-icon name="workflows" [size]="14" />
            Start an order-action run to see one
          </a>
        </app-empty-state>
      } @else {
        <p class="count dim">
          {{ approvals().length }}
          {{ approvals().length === 1 ? 'action is' : 'actions are' }} waiting on you.
        </p>
      }

      @for (approval of approvals(); track approval.approvalId) {
        <div class="card approval">
          <div class="approval-head">
            <div class="identity">
              <span class="mono name">{{ approval.capabilityName }}</span>
              <app-risk-indicator [risk]="approval.risk" />
            </div>

            <div class="requested">
              <span>
                requested by <strong>{{ approval.requestedBy }}</strong>
              </span>
              <span class="dim">{{ approval.requestedAt | date: 'd MMM, HH:mm' }}</span>
            </div>
          </div>

          <p class="effect">{{ approval.expectedEffect }}</p>

          <div class="section">
            <div class="section-label">
              Exactly what will run
              <span class="bound">
                <app-icon name="guardrail" [size]="11" />
                bound by hash
              </span>
            </div>
            @if (editing() === approval.approvalId) {
              <textarea
                class="edit"
                rows="6"
                [value]="draft()"
                (input)="draft.set($any($event.target).value)"
                aria-label="Corrected arguments"
              ></textarea>

              <p class="note warn">
                Saving these replaces what will run and <strong>discards approvals already
                given</strong> — they were agreement to the previous arguments. The corrected action
                is re-checked against policy, so it may need more approvers than this one did.
              </p>

              <div class="edit-actions">
                <button
                  class="secondary small"
                  [disabled]="deciding() === approval.approvalId"
                  (click)="saveEdit(approval)"
                >
                  Save arguments
                </button>
                <button class="subtle small" (click)="editing.set(null)">Cancel</button>
              </div>
            } @else {
              <pre>{{ pretty(approval.arguments) }}</pre>
              <p class="note">
                The approval is bound to these arguments. Approving this cannot authorise a different
                order.
                @if (approval.editedBy) {
                  <strong>{{ approval.editedBy }} corrected them</strong>, so this is what will run
                  rather than what the model proposed.
                }
              </p>

              <button
                class="subtle small"
                [disabled]="deciding() === approval.approvalId"
                (click)="startEditing(approval)"
              >
                Correct these arguments
              </button>
            }
          </div>

          @if (approval.approvalsRequired > 1 || approval.approverRole) {
            <!-- An approver has to know their click is not the last word, or they will walk away
                 believing the action has run. -->
            <div class="notice info quorum">
              <app-icon name="approvals" [size]="14" />
              <span>
                Needs {{ approval.approvalsRequired }} separate approvals
                @if (approval.approverRole) {
                  from people holding <strong>{{ approval.approverRole }}</strong>
                }
                &mdash; {{ approval.approvalsRecorded }} so far. It will not run until the last one.
              </span>
            </div>
          }

          <div class="section">
            <div class="section-label">Stated reason</div>
            <div class="rationale">
              <app-icon name="info" [size]="13" />
              <span>{{ approval.rationale || 'No reason given.' }}</span>
            </div>
            <p class="note">
              An unverified claim by the model. The platform does not vouch for it.
            </p>
          </div>

          <div class="field">
            <label [attr.for]="'reason-' + approval.approvalId">
              Your decision note
              <span class="dim">— recorded in the audit trail</span>
            </label>
            <input
              [id]="'reason-' + approval.approvalId"
              [(ngModel)]="reasons[approval.approvalId]"
              placeholder="Confirmed with the customer by phone"
            />
          </div>

          <div class="decide">
            <button
              (click)="decide(approval, true)"
              [disabled]="deciding() === approval.approvalId"
            >
              @if (deciding() === approval.approvalId) {
                <app-icon name="running" [size]="14" class="spin" />
                Working&hellip;
              } @else {
                <app-icon name="check" [size]="14" />
                Approve and resume
              }
            </button>

            <button
              class="danger"
              (click)="decide(approval, false)"
              [disabled]="deciding() === approval.approvalId"
            >
              <app-icon name="close" [size]="14" />
              Reject
            </button>

            <a class="run-link" [routerLink]="['/workflows', approval.workflowExecutionId]">
              View the run
            </a>

            <span class="expiry"> expires {{ approval.expiresAt | date: 'd MMM, HH:mm' }} </span>
          </div>
        </div>
      }
    }
  `,
  styleUrl: './approvals.page.css',
})
export class ApprovalsPage {
  private readonly api = inject(WorkbenchApi);
  private readonly session = inject(Session);

  protected readonly approvals = signal<readonly PendingApproval[]>([]);
  protected readonly busy = signal(false);
  protected readonly deciding = signal<string | null>(null);
  protected readonly editing = signal<string | null>(null);
  protected readonly draft = signal('');
  protected readonly problem = signal<ProblemDetails | null>(null);

  protected reasons: Record<string, string> = {};

  /** Mirrors the server check. The listing endpoint refuses without it, so this also avoids a
      request that is certain to be refused. */
  protected readonly canDecide = computed(() => this.session.has('highrisk.execute'));

  protected readonly isRetryable = isRetryable;

  constructor() {
    if (this.canDecide()) {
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

  protected startEditing(approval: PendingApproval): void {
    // Seeded with the formatted arguments, so a correction starts from what is actually there
    // rather than from an empty box somebody has to retype.
    this.draft.set(this.pretty(approval.arguments));
    this.editing.set(approval.approvalId);
  }

  /**
   * Sends corrected arguments. Deliberately does not approve.
   *
   * An approver who could edit and approve in one action could raise an amount past the rule that
   * gated it and authorise it in the same click. The server enforces this too; the screen simply
   * should not offer it.
   */
  protected async saveEdit(approval: PendingApproval): Promise<void> {
    this.deciding.set(approval.approvalId);
    this.problem.set(null);

    try {
      await firstValueFrom(
        this.api.approve(
          approval.workflowExecutionId,
          this.reasons[approval.approvalId] ?? '',
          this.draft(),
        ),
      );

      this.editing.set(null);
      await this.refresh();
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
