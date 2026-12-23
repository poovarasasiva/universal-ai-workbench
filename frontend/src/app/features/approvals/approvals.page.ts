import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { PendingApproval, ProblemDetails } from '../../core/api.types';
import { isRetryable, toProblem } from '../../core/problem';
import { Session } from '../../core/session';
import { IconComponent } from '../../shared/ui/icon';
import { PageHeaderComponent } from '../../shared/ui/page-header';
import { EmptyStateComponent } from '../../shared/ui/empty-state';
import { ApprovalCard } from './components/approval-card';
import { ApprovalExplainer } from './components/approval-explainer';
import { prettyJson } from './data/pretty';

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
    RouterLink,
    IconComponent,
    PageHeaderComponent,
    EmptyStateComponent,
    ApprovalCard,
    ApprovalExplainer,
  ],
  templateUrl: './approvals.page.html',
  host: { '(document:visibilitychange)': 'poll()' },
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

  /** False until the first load lands, so the empty state never flashes before the queue. */
  protected readonly loaded = signal(false);
  private readonly updatedAt = signal<number | null>(null);
  private readonly now = signal(Date.now());
  protected readonly stale = signal(false);

  protected readonly updated = computed(() => {
    const at = this.updatedAt();

    if (at === null) {
      return '';
    }

    const seconds = Math.max(0, Math.round((this.now() - at) / 1000));
    return seconds < 5 ? 'Updated just now' : `Updated ${seconds}s ago`;
  });

  /** Mirrors the server check. The listing endpoint refuses without it, so this also avoids a
      request that is certain to be refused. */
  protected readonly canDecide = computed(() => this.session.has('highrisk.execute'));

  protected readonly isRetryable = isRetryable;

  constructor() {
    if (this.canDecide()) {
      void this.refresh();

      const poll = setInterval(() => void this.poll(), 30_000);
      const tick = setInterval(() => this.now.set(Date.now()), 5_000);
      inject(DestroyRef).onDestroy(() => {
        clearInterval(poll);
        clearInterval(tick);
      });
    }
  }

  /**
   * The quiet refresh. It never shows a spinner or clears an error, and cards are tracked by id,
   * so a half-typed note or correction survives it. A hidden tab asks for nothing, and catches up
   * when it is shown again.
   */
  protected async poll(): Promise<void> {
    if (document.hidden || !this.canDecide() || this.deciding() || this.busy()) {
      return;
    }

    try {
      const result = await firstValueFrom(this.api.approvals());

      if (!this.deciding()) {
        this.approvals.set(result.approvals);
        this.touch();
      }
    } catch (error: unknown) {
      // The queue on screen stays. A rate limit just means the next poll tries again; anything
      // else is reported in the header as possibly out of date.
      if (toProblem(error).status !== 429) {
        this.stale.set(true);
      }
    }
  }

  private touch(): void {
    this.loaded.set(true);
    this.stale.set(false);
    this.updatedAt.set(Date.now());
    this.now.set(Date.now());
  }

  protected async refresh(): Promise<void> {
    this.busy.set(true);
    this.problem.set(null);

    try {
      const result = await firstValueFrom(this.api.approvals());
      this.approvals.set(result.approvals);
      this.touch();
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
    this.draft.set(prettyJson(approval.arguments));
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
}
