import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { RunStream } from '../../core/run-stream';
import { AuditEntry, ProblemDetails, WorkflowRun } from '../../core/api.types';
import { toProblem } from '../../core/problem';
import { IconComponent } from '../../core/ui/icon';
import { BadgeComponent, BadgeTone } from '../../core/ui/badge';
import { BackLinkComponent } from '../../core/ui/back-link';
import { EmptyStateComponent } from '../../core/ui/empty-state';
import { isActive, lookFor, stopReasonLabel, stopReasonMeaning } from './run-status';
import { elapsedBetween } from '../../core/duration';

/** While a run is live. Fast enough to feel live, slow enough not to be thousands of requests. */
const LIVE_POLL_MS = 3000;

/**
 * How often to poll while the journal stream is connected.
 *
 * Still polled, deliberately. The stream carries what happened; the run's own row carries the
 * result, the stop reason and the token totals, and those are written when the run ends rather
 * than as events. A slow poll behind a live stream is a safety net, not the mechanism.
 */
const STREAMED_POLL_MS = 20000;

/**
 * Pause before re-opening a stream that ended while the run was still going.
 *
 * Without it the reconnect loop is unbounded: a server that closes the connection as soon as it
 * opens - a proxy with a short idle timeout, a load balancer that dislikes long responses - would
 * be reconnected to as fast as the event loop allows. A test caught this by exhausting memory,
 * which is the polite version of what it would do to a browser tab.
 */
const RECONNECT_MS = 1000;

/** After a transient failure. The run is still going; giving up would strand the page. */
const RETRY_POLL_MS = 5000;

/**
 * One workflow run.
 *
 * The timeline shows the actor, the step name, its outcome and how long it took. It deliberately
 * does not show model reasoning - the response contract excludes it, so there is nothing here to
 * render even if someone wanted it.
 */
@Component({
  selector: 'app-workflow-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, IconComponent, BadgeComponent, BackLinkComponent, EmptyStateComponent],
  template: `
    <app-back-link to="/workflows" label="Workflows" />

    @if (problem(); as failure) {
      <div class="notice error">
        <app-icon name="failed" [size]="14" />
        <div>
          <strong>{{ failure.title }}</strong>
          <div>{{ failure.detail }}</div>
        </div>
      </div>
    }

    @if (run(); as workflow) {
      <header class="run-head">
        <div class="titles">
          <h1 class="mono">{{ workflow.workflow }}</h1>

          <div class="status-row">
            <app-badge [tone]="look().tone" [icon]="look().icon">{{ workflow.status }}</app-badge>

            @if (stopLabel(); as label) {
              <app-badge tone="neutral">{{ label }}</app-badge>
            }

            <!--
              The reason, where there is one, in place of the generic status meaning. "Stopped
              deliberately" is accurate for a cancellation and unhelpful for a rejection - it
              describes the shape of the event and hides the part that matters.
            -->
            <span class="meaning">{{ stopMeaning() ?? look().meaning }}</span>
          </div>
        </div>

        @if (live()) {
          <button class="secondary" (click)="cancel()">
            <app-icon name="close" [size]="14" />
            Cancel run
          </button>
        }
      </header>

      @if (live()) {
        <div class="progress" role="status" aria-live="polite">
          <app-icon name="running" [size]="14" class="spin" />
          <span>{{ workflow.currentStep ?? 'Starting' }}&hellip;</span>
          <span class="dim">{{
            streaming() ? 'live' : 'refreshing every ' + pollSeconds + 's'
          }}</span>
        </div>
      }

      <div class="card identifiers">
        <div class="pair">
          <span class="key">Run</span>
          <span class="mono value">{{ workflow.workflowId }}</span>
        </div>
        <div class="pair">
          <span class="key">Correlation</span>
          <span class="mono value">{{ workflow.correlationId }}</span>
        </div>
        @if (elapsed(); as duration) {
          <div class="pair">
            <span class="key">Took</span>
            <span class="value">{{ duration }}</span>
          </div>
        }
      </div>

      @if (workflow.status === 'WaitingForApproval') {
        <div class="notice warn approval">
          <app-icon name="approvals" [size]="16" />
          <div>
            <strong>Waiting for approval.</strong>
            Nothing has been changed. The action is held until an authorised person decides.
            <div class="approval-action">
              <a routerLink="/approvals">Review it &rarr;</a>
            </div>
          </div>
        </div>
      }

      <h2>Steps</h2>

      @if (workflow.steps.length === 0) {
        <app-empty-state
          icon="pending"
          title="No steps yet"
          [detail]="
            live()
              ? 'The run has started. Steps appear here as they complete.'
              : 'This run recorded no steps before it ended.'
          "
        />
      } @else {
        <div class="card steps">
          @for (step of workflow.steps; track step.sequence) {
            <div class="step">
              <div class="seq">{{ step.sequence }}</div>

              <div class="detail">
                <div class="actor">{{ step.actor }}</div>
                <div class="name">{{ step.name }}</div>
                @if (step.summary) {
                  <div class="summary">{{ step.summary }}</div>
                }
              </div>

              <div class="outcome">
                <app-badge [tone]="stepTone(step.status)">{{ step.status }}</app-badge>
                @if (step.durationMs > 0) {
                  <div class="ms">{{ (step.durationMs / 1000).toFixed(1) }}s</div>
                }
              </div>
            </div>
          }
        </div>
      }

      @if (workflow.result) {
        <h2>Result</h2>
        <div class="card">
          <div class="answer">{{ workflow.result }}</div>
        </div>
      }

      @if (workflow.error || stopMeaning()) {
        <h2>Why it stopped</h2>
        <!--
          A rejection is not a failure, and colouring it red says it was. An approval gate doing
          its job is the system working.
        -->
        <div class="notice" [class.error]="isFault()" [class.warn]="!isFault()">
          <app-icon [name]="isFault() ? 'failed' : 'approvals'" [size]="14" />
          <div>
            @if (stopMeaning(); as meaning) {
              <strong>{{ meaning }}</strong>
            }
            @if (workflow.error) {
              <div>{{ workflow.error }}</div>
            }
          </div>
        </div>
      }

      @if (tools().length > 0) {
        <h2>Capabilities called</h2>
        <div class="card table-card">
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
                  <td class="dim">{{ entry.risk }}</td>
                  <td>
                    <app-badge [tone]="auditTone(entry.result)">{{ entry.result }}</app-badge>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    } @else if (!problem()) {
      <div class="card loading">
        <span class="skeleton" style="width:30%;height:22px"></span>
        <span class="skeleton" style="width:18%;height:14px"></span>
        <span class="skeleton" style="width:60%;height:14px"></span>
      </div>
    }
  `,
  styles: [
    `
      .run-head {
        display: flex;
        align-items: flex-start;
        justify-content: space-between;
        gap: var(--s4);
        margin-bottom: var(--s4);
      }

      .run-head h1 {
        margin: 0 0 var(--s2);
        font-size: 22px;
      }

      .status-row {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--s2);
      }

      .meaning {
        color: var(--text-subtle);
        font-size: 12.5px;
      }

      .progress {
        display: flex;
        align-items: center;
        gap: var(--s2);
        padding: var(--s2) var(--s3);
        margin-bottom: var(--s4);
        background: var(--discovery-surface);
        border-radius: var(--radius);
        color: var(--discovery-text);
        font-size: 13px;
      }

      .progress .dim {
        margin-left: auto;
        font-size: 11.5px;
        opacity: 0.8;
        color: inherit;
      }

      /* ---- Identifiers ---- */

      .identifiers {
        display: flex;
        flex-wrap: wrap;
        gap: var(--s6);
        padding: var(--s3) var(--s4);
      }

      .pair {
        display: flex;
        flex-direction: column;
        gap: 2px;
        min-width: 0;
      }

      .pair .key {
        color: var(--text-subtlest);
        font-size: 11px;
        font-weight: 700;
        letter-spacing: 0.04em;
        text-transform: uppercase;
      }

      .pair .value {
        color: var(--text);
      }

      .approval {
        align-items: flex-start;
      }

      .approval-action {
        margin-top: var(--s2);
      }

      /* ---- Steps ---- */

      .steps {
        padding: 0 var(--s4);
      }

      .step {
        align-items: flex-start;
      }

      .seq {
        display: grid;
        place-items: center;
        width: 24px;
        height: 24px;
        flex: none;
        border-radius: 50%;
        background: var(--surface-hover);
        color: var(--text-subtle);
        font-size: 11.5px;
        font-weight: 700;
      }

      .detail {
        flex: 1;
        min-width: 0;
      }

      .detail .actor {
        color: var(--text-subtlest);
        font-size: 11px;
        font-weight: 700;
        letter-spacing: 0.04em;
        text-transform: uppercase;
      }

      .detail .name {
        margin-top: 1px;
        font-weight: 500;
      }

      .detail .summary {
        margin-top: var(--s1);
        color: var(--text-subtle);
        font-size: 12.5px;
      }

      .outcome {
        flex: none;
        text-align: right;
      }

      .outcome .ms {
        margin-top: var(--s1);
        color: var(--text-subtlest);
        font-size: 11.5px;
      }

      .table-card {
        padding: 0;
        overflow: hidden;
      }

      .loading {
        display: flex;
        flex-direction: column;
        gap: var(--s3);
      }
    `,
  ],
})
export class WorkflowDetailPage {
  private readonly api = inject(WorkbenchApi);
  private readonly runStream = inject(RunStream);

  /** Bound from the route by withComponentInputBinding. */
  readonly id = input.required<string>();

  protected readonly run = signal<WorkflowRun | null>(null);
  protected readonly tools = signal<readonly AuditEntry[]>([]);
  protected readonly problem = signal<ProblemDetails | null>(null);

  protected readonly pollSeconds = LIVE_POLL_MS / 1000;

  protected readonly look = computed(() => lookFor(this.run()?.status ?? ''));

  /** Why it stopped, when it stopped short. Null while running or after completing normally. */
  protected readonly stopMeaning = computed(() => stopReasonMeaning(this.run()?.stopReason));
  protected readonly stopLabel = computed(() => stopReasonLabel(this.run()?.stopReason));

  /** A genuine failure, as opposed to a deliberate stop. Decides whether this reads as red. */
  protected readonly isFault = computed(() => {
    const reason = this.run()?.stopReason;
    return reason === 'Fault' || reason === 'Timeout' || reason === 'Abandoned';
  });

  /** Still moving on its own. WaitingForApproval is not live - it is waiting for a person. */
  protected readonly live = computed(() => {
    const status = this.run()?.status;
    return status === 'Pending' || status === 'Running';
  });

  private timer?: ReturnType<typeof setTimeout>;
  private stopped = false;

  /** Aborts the journal stream when the run changes or the page goes away. */
  private streamAbort?: AbortController;

  /** Highest journal sequence seen, so a reconnect resumes rather than replays. */
  private lastSequence = 0;

  /** True while the stream is delivering events, which is what slows the poll down. */
  protected readonly streaming = signal(false);

  constructor() {
    /*
     * Polling starts from an effect, not from the constructor.
     *
     * A required input has no value during construction - reading it there throws NG0950, which
     * is exactly what happened: the first poll threw, the catch reported "Request failed", and
     * the retry five seconds later succeeded and showed the run. The visible symptom was a run
     * that appeared to fail and then quietly start working.
     *
     * An effect also fixes something ngOnInit could not. Angular reuses this component when only
     * the route parameter changes, so navigating from one run to another ran ngOnInit once and
     * kept polling the first id forever. The effect re-runs when the id changes and restarts
     * against the new one.
     */
    effect(() => {
      const id = this.id();

      // Abandon whatever the previous id was still waiting on.
      this.cancelTimer();
      this.stopped = false;

      this.run.set(null);
      this.tools.set([]);
      this.problem.set(null);
      this.lastSequence = 0;

      void this.poll(id);
      void this.stream(id);
    });

    inject(DestroyRef).onDestroy(() => {
      this.stopped = true;
      this.cancelTimer();
      this.cancelStream();
    });
  }

  private cancelTimer(): void {
    if (this.timer) {
      clearTimeout(this.timer);
      this.timer = undefined;
    }
  }

  private cancelStream(): void {
    this.streamAbort?.abort();
    this.streamAbort = undefined;
    this.streaming.set(false);
  }

  /**
   * Follows the run's journal, reconnecting until the run ends or the page leaves.
   *
   * Each event triggers a refresh of the run rather than being rendered from directly. The events
   * say what happened; the run's row says what it means - result, stop reason, token totals - and
   * keeping one source of truth for what is drawn avoids the page showing a step list that
   * disagrees with the status beside it.
   *
   * Polling is never turned off, only slowed. If the stream drops and cannot be re-established -
   * an old browser, a proxy that buffers, a network that forbids long connections - the page keeps
   * working exactly as it did before, which is the point of a fallback.
   */
  private async stream(id: string): Promise<void> {
    this.cancelStream();

    while (!this.stopped && id === this.id()) {
      const abort = new AbortController();
      this.streamAbort = abort;

      let received = false;

      await this.runStream.watch(
        id,
        this.lastSequence,
        (event) => {
          received = true;
          this.streaming.set(true);
          this.lastSequence = Math.max(this.lastSequence, event.sequence);

          // Refresh immediately rather than waiting for the next poll. This is what makes the
          // page feel live: a step completes and the view updates within a request, not within
          // the poll interval.
          void this.poll(id);
        },
        abort.signal,
      );

      if (this.stopped || id !== this.id()) {
        return;
      }

      // The server closes the stream on a terminal event, so a run that has finished should not
      // be reconnected to.
      if (!isActive(this.run()?.status ?? '')) {
        this.streaming.set(false);
        return;
      }

      if (!received) {
        // Opened and delivered nothing, or failed to open at all. Stop trying and leave the page
        // on its ordinary poll rather than reconnecting in a tight loop.
        this.streaming.set(false);
        return;
      }

      // Never reconnect immediately, even after a stream that was working. The run is still
      // active, so the connection ending is unexpected, and whatever ended it will most likely
      // end the next one just as quickly.
      await new Promise((resolve) => setTimeout(resolve, RECONNECT_MS));
    }
  }

  protected stepTone(status: string): BadgeTone {
    switch (status) {
      case 'completed':
        return 'success';
      case 'failed':
        return 'danger';
      case 'running':
        return 'running';
      default:
        return 'neutral';
    }
  }

  protected auditTone(result: string): BadgeTone {
    switch (result) {
      case 'succeeded':
        return 'success';
      case 'denied':
        return 'danger';
      case 'approval_required':
        return 'warning';
      default:
        return 'neutral';
    }
  }

  /**
   * How long the run took. Null for an abandoned run, which has no honest duration - see
   * elapsedBetween.
   */
  protected elapsed(): string | null {
    const run = this.run();

    return elapsedBetween(run?.startedAt, run?.completedAt, run?.abandoned);
  }

  protected async cancel(): Promise<void> {
    try {
      await firstValueFrom(this.api.cancelWorkflow(this.id()));
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    }
  }

  /**
   * @param id the run this poll belongs to. Passed rather than read from the signal so a timer
   * scheduled before a navigation cannot write another run's state into this page.
   */
  private async poll(id: string): Promise<void> {
    if (this.stopped || id !== this.id()) {
      return;
    }

    // A poll can now be triggered by a journal event as well as by the timer. Cancelling the
    // pending one stops the two schedules compounding into an ever-faster loop.
    this.cancelTimer();

    try {
      const run = await firstValueFrom(this.api.workflow(id));

      // The id may have changed while this request was in flight.
      if (id !== this.id()) {
        return;
      }

      this.run.set(run);
      this.problem.set(null);

      if (isActive(run.status) && run.status !== 'WaitingForApproval') {
        // Slower behind a live stream, because the stream is what drives the updates. The poll
        // stays as the net that catches a dropped connection.
        this.timer = setTimeout(
          () => void this.poll(id),
          this.streaming() ? STREAMED_POLL_MS : LIVE_POLL_MS,
        );

        return;
      }

      // Terminal, or parked awaiting a person. Load the capability record once rather than on
      // every poll.
      await this.loadTools(run.correlationId);
    } catch (error: unknown) {
      this.problem.set(toProblem(error));

      // Keep polling through a transient failure - the run is still going, and giving up here
      // would strand the page on an error while the work completes behind it.
      if (!this.stopped && id === this.id()) {
        this.timer = setTimeout(() => void this.poll(id), RETRY_POLL_MS);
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
