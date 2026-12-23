import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { RunStream } from '../../core/run-stream';
import { AuditEntry, ProblemDetails, WorkflowRun } from '../../core/api.types';
import { toProblem } from '../../core/problem';
import { IconComponent } from '../../shared/ui/icon';
import { BadgeComponent } from '../../shared/ui/badge';
import { BackLinkComponent } from '../../shared/ui/back-link';
import { EmptyStateComponent } from '../../shared/ui/empty-state';
import { RunProgress } from './components/run-progress/run-progress';
import { RunCapabilities } from './components/run-capabilities/run-capabilities';
import { RunStatusChip } from './components/run-status-chip/run-status-chip';
import { RunTimeline } from './components/run-timeline/run-timeline';
import { profileFor } from './data/agents.data';
import { timelineFor } from './data/expected-steps.data';
import { CapabilityCall, RunTrace, TraceState } from './data/run-trace';
import { isActive, lookFor, stopReasonLabel, stopReasonMeaning } from './data/run-status';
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
  imports: [
    RouterLink,
    IconComponent,
    BadgeComponent,
    BackLinkComponent,
    EmptyStateComponent,
    RunCapabilities,
    RunProgress,
    RunStatusChip,
    RunTimeline,
  ],
  templateUrl: './workflow-detail.page.html',
  styleUrl: './workflow-detail.page.css',
})
export class WorkflowDetailPage {
  private readonly api = inject(WorkbenchApi);
  private readonly runStream = inject(RunStream);
  private readonly runTrace = inject(RunTrace);

  /** Bound from the route by withComponentInputBinding. */
  readonly id = input.required<string>();

  protected readonly run = signal<WorkflowRun | null>(null);
  protected readonly calls = signal<readonly CapabilityCall[]>([]);
  protected readonly trace = signal<TraceState>('ok');
  protected readonly cancelling = signal(false);
  protected readonly problem = signal<ProblemDetails | null>(null);

  protected readonly pollSeconds = LIVE_POLL_MS / 1000;

  protected readonly agent = computed(() => profileFor(this.run()?.workflow ?? ''));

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

  /** Recorded steps plus, while the run is open, the ones still to come. */
  protected readonly steps = computed(() => {
    const run = this.run();

    return run
      ? timelineFor(run.workflow, run.steps, this.live(), isActive(run.status))
      : [];
  });

  private timer?: ReturnType<typeof setTimeout>;
  /** The state of the run its tool calls were last loaded for, so they are not fetched twice. */
  private toolsLoadedFor = '';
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
      this.calls.set([]);
      this.cancelling.set(false);
      this.problem.set(null);
      this.lastSequence = 0;
      this.toolsLoadedFor = '';

      // Untracked so that nothing these read can restart the effect. Only a new id should.
      untracked(() => {
        void this.poll(id);
        void this.stream(id);
      });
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
          // the poll interval. A finished run replays its whole journal, which changes nothing
          // and would cost one request per event.
          const status = this.run()?.status;

          if (!status || isActive(status)) {
            void this.poll(id);
          }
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

  /**
   * How long the run took. Null for an abandoned run, which has no honest duration - see
   * elapsedBetween.
   */
  protected elapsed(): string | null {
    const run = this.run();

    return elapsedBetween(run?.startedAt, run?.completedAt, run?.abandoned);
  }

  protected async cancel(): Promise<void> {
    this.cancelling.set(true);

    try {
      await firstValueFrom(this.api.cancelWorkflow(this.id()));
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
      this.cancelling.set(false);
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
        this.schedule(id, this.streaming() ? STREAMED_POLL_MS : LIVE_POLL_MS);

        return;
      }

      // Terminal, or parked awaiting a person. Load the capability record once rather than on
      // every poll.
      const state = `${run.correlationId}:${run.status}:${run.stepCount}`;

      if (state !== this.toolsLoadedFor) {
        this.toolsLoadedFor = state;
        await this.loadTools(run.correlationId);
      }
    } catch (error: unknown) {
      this.problem.set(toProblem(error));

      // Keep polling through a transient failure - the run is still going, and giving up here
      // would strand the page on an error while the work completes behind it.
      if (!this.stopped && id === this.id()) {
        this.timer = setTimeout(() => void this.poll(id), RETRY_POLL_MS);
      }
    }
  }

  /** A hidden tab has no reader, so the poll waits until it is looked at again. */
  private schedule(id: string, delay: number): void {
    this.timer = setTimeout(() => {
      if (document.hidden) {
        this.schedule(id, delay);
      } else {
        void this.poll(id);
      }
    }, delay);
  }

  private async loadTools(correlationId: string): Promise<void> {
    let entries: AuditEntry[];

    try {
      const audit = await firstValueFrom(this.api.audit(correlationId));
      entries = audit.entries.filter((entry) => entry.tool);
    } catch {
      // Needs admin.manage. Its absence is not an error worth showing here.
      entries = [];
    }

    if (entries.length === 0) {
      this.calls.set([]);
      return;
    }

    const described = await this.runTrace.describe(correlationId, entries);

    if (this.run()?.correlationId === correlationId) {
      this.calls.set(described.calls);
      this.trace.set(described.trace);
    }
  }
}
