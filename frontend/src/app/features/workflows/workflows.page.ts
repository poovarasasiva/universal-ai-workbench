import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { ProblemDetails, WorkflowDefinition, WorkflowRunSummary } from '../../core/api.types';
import { toProblem } from '../../core/problem';
import { IconComponent } from '../../core/ui/icon';
import { PageHeaderComponent } from '../../core/ui/page-header';
import { RunListComponent } from './run-list';
import { ACTIVE_STATUSES, isProgressing } from './run-status';

/** How often the list refreshes while a run is moving under its own power. */
const POLL_MS = 4000;

/**
 * How often it refreshes when the only unfinished runs are waiting on a person.
 *
 * Slower by an order of magnitude, because nothing will change until somebody decides - possibly
 * in another tab, which is why it is polled at all rather than not.
 */
const WAITING_POLL_MS = 30_000;

/**
 * Starting a workflow, and finding the ones already started.
 *
 * A run is started, not awaited: the API returns 202 with an id because a multi-agent run takes
 * minutes, far longer than any sensible HTTP timeout. Navigating to the detail page is the honest
 * representation of that - the work continues whether or not this tab stays open.
 */
@Component({
  selector: 'app-workflows',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, IconComponent, PageHeaderComponent, RunListComponent],
  template: `
    <app-page-header
      title="Workflows"
      subtitle="Workflows run in the background. Leaving this page, or closing the browser, does not stop one — state is persisted, so a run survives the process that started it."
    />

    <div class="card launcher">
      <div class="fields">
        <div class="field">
          <label for="workflow">Workflow</label>
          <select id="workflow" [(ngModel)]="workflow">
            <option value="">Choose automatically from the request</option>
            @for (definition of definitions(); track definition.name) {
              <option [value]="definition.name">{{ definition.name }}</option>
            }
          </select>

          <p class="hint">
            @if (selected(); as definition) {
              {{ definition.description }}
              @if (definition.supportsHumanApproval) {
                &middot; <strong>can pause for approval</strong>
              }
            } @else {
              The request is routed to whichever workflow fits it.
            }
          </p>
        </div>

        <div class="field">
          <label for="input">Request</label>
          <textarea
            id="input"
            [(ngModel)]="input"
            (keydown.control.enter)="start()"
            placeholder="Why did customer Acme Industrial have authentication failures yesterday?"
          ></textarea>
        </div>
      </div>

      <!--
        The action row. One primary action, and the examples demoted to text buttons beside it -
        previously all three were the same weight, so the eye had to read three buttons to find
        the one that does the thing.
      -->
      <div class="actions">
        <button class="start" (click)="start()" [disabled]="busy() || !input.trim()">
          @if (busy()) {
            <app-icon name="running" [size]="14" class="spin" />
            Starting&hellip;
          } @else {
            <app-icon name="run" [size]="14" />
            Start run
          }
        </button>

        <span class="or">or try</span>

        @for (example of examples; track example.input) {
          <button class="subtle small" (click)="use(example)">
            {{ example.label }}
          </button>
        }

        <span class="shortcut"> <strong>Ctrl</strong> + <strong>Enter</strong> </span>
      </div>
    </div>

    @if (problem(); as failure) {
      <div class="notice error">
        <app-icon name="failed" [size]="14" />
        <div>
          <strong>{{ failure.title }}</strong>
          <div>{{ failure.detail }}</div>
          @if (failure.code === 'rate_limit.exceeded') {
            <div class="dim">
              Starting a run draws on a small burst budget. Polling an existing run does not.
            </div>
          }
        </div>
      </div>
    }

    <div class="card-head runs-head">
      <div class="runs-title">
        <h2>Runs</h2>
        @if (progressingCount() > 0) {
          <span class="live">
            <span class="pip"></span>
            {{ progressingCount() }} running &middot; refreshing automatically
          </span>
        } @else if (waitingCount() > 0) {
          <!-- Not running. Saying so avoids implying the platform is working on something when it
               is in fact waiting for a person. -->
          <span class="live waiting">
            {{ waitingCount() }}
            {{ waitingCount() === 1 ? 'run is' : 'runs are' }} waiting for a decision
          </span>
        }
      </div>

      <div class="row">
        <div class="filters" role="group" aria-label="Filter runs by status">
          @for (option of filters; track option.value) {
            <button
              class="filter"
              [class.picked]="filter() === option.value"
              [attr.aria-pressed]="filter() === option.value"
              (click)="setFilter(option.value)"
            >
              {{ option.label }}
            </button>
          }
        </div>

        <button
          class="subtle small icon-only"
          (click)="loadRuns()"
          [disabled]="loadingRuns()"
          aria-label="Refresh runs"
          title="Refresh"
        >
          <app-icon name="refresh" [size]="14" [class.spin]="loadingRuns()" />
        </button>
      </div>
    </div>

    @if (listProblem(); as failure) {
      <div class="notice error">
        <app-icon name="failed" [size]="14" />
        <div>
          <strong>{{ failure.title }}</strong>
          <div>{{ failure.detail }}</div>
          <button class="secondary small retry" (click)="loadRuns()" [disabled]="loadingRuns()">
            <app-icon name="refresh" [size]="13" [class.spin]="loadingRuns()" />
            Try again
          </button>
        </div>
      </div>
    } @else {
      <app-run-list [runs]="runs()" [loading]="loadingRuns()" [filtered]="filter() !== ''" />
    }
  `,
  styles: [
    `
      .launcher {
        margin-bottom: var(--s6);
      }

      .fields {
        display: grid;
        gap: var(--s4);
      }

      .hint {
        margin: var(--s1) 0 0;
        color: var(--text-subtlest);
        font-size: 12px;
      }

      .actions {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--s2);
        margin-top: var(--s4);
        padding-top: var(--s4);
        border-top: 1px solid var(--border-subtle);
      }

      button.start {
        height: 34px;
        padding: 0 var(--s4);
        font-weight: 600;
      }

      .or {
        margin-left: var(--s2);
        color: var(--text-subtlest);
        font-size: 12px;
      }

      .shortcut {
        margin-left: auto;
        color: var(--text-subtlest);
        font-size: 11.5px;
      }

      .shortcut strong {
        padding: 1px 4px;
        background: var(--surface-hover);
        border-radius: var(--radius-sm);
        font-weight: 600;
      }

      /* ---- Runs header ---- */

      .runs-head {
        margin-bottom: var(--s3);
      }

      .runs-title {
        display: flex;
        align-items: center;
        gap: var(--s3);
      }

      .runs-title h2 {
        margin: 0;
      }

      .live {
        display: inline-flex;
        align-items: center;
        gap: var(--s2);
        color: var(--text-subtlest);
        font-size: 12px;
      }

      .live.waiting {
        color: var(--warning-text);
      }

      .pip {
        width: 6px;
        height: 6px;
        border-radius: 50%;
        background: var(--discovery-text);
        animation: pip 1.6s var(--ease) infinite;
      }

      @keyframes pip {
        0%,
        100% {
          opacity: 1;
        }
        50% {
          opacity: 0.3;
        }
      }

      /* ---- Filters: a segmented control, not five equal buttons ---- */

      .filters {
        display: inline-flex;
        gap: 2px;
        padding: 2px;
        background: var(--surface-hover);
        border-radius: var(--radius);
      }

      button.filter {
        height: 24px;
        padding: 0 var(--s3);
        background: transparent;
        border-radius: var(--radius-sm);
        color: var(--text-subtle);
        font-size: 12.5px;
        font-weight: 500;
      }

      button.filter:hover:not(:disabled) {
        background: transparent;
        color: var(--text);
      }

      button.filter:active:not(:disabled) {
        transform: none;
      }

      button.retry {
        margin-top: var(--s2);
      }

      button.filter.picked {
        background: var(--surface-raised);
        color: var(--text);
        box-shadow: var(--shadow-raised);
      }
    `,
  ],
})
export class WorkflowsPage {
  private readonly api = inject(WorkbenchApi);
  private readonly router = inject(Router);

  protected input = '';
  protected workflow = '';

  protected readonly busy = signal(false);
  protected readonly problem = signal<ProblemDetails | null>(null);
  protected readonly definitions = signal<readonly WorkflowDefinition[]>([]);
  protected readonly runs = signal<readonly WorkflowRunSummary[]>([]);
  protected readonly loadingRuns = signal(false);
  protected readonly filter = signal('');

  /** Why the list is empty, when it is empty because something went wrong. */
  protected readonly listProblem = signal<ProblemDetails | null>(null);

  protected readonly filters = [
    { label: 'All', value: '' },
    { label: 'Active', value: 'active' },
    { label: 'Completed', value: 'Completed' },
    { label: 'Failed', value: 'Failed' },
  ];

  protected readonly examples = [
    {
      label: 'Investigate an incident',
      workflow: 'incident-investigation',
      input: 'Why did customer Acme Industrial have authentication failures yesterday?',
    },
    {
      label: 'Cancel an order (needs approval)',
      workflow: 'order-action',
      input: 'Please cancel order ORD-1005, the customer changed their mind.',
    },
  ];

  /** Unfinished runs, for the banner and the filter. */
  protected readonly activeCount = computed(
    () => this.runs().filter((run) => ACTIVE_STATUSES.includes(run.status)).length,
  );

  /** Of those, the ones that will move without anybody doing anything. */
  protected readonly progressingCount = computed(
    () => this.runs().filter((run) => isProgressing(run.status)).length,
  );

  /** Unfinished, but parked until a person decides. */
  protected readonly waitingCount = computed(() => this.activeCount() - this.progressingCount());

  protected readonly selected = computed(() =>
    this.definitions().find((definition) => definition.name === this.workflow),
  );

  constructor() {
    // Loaded from the registry so the list cannot drift from what the deployment actually runs,
    // and so a workflow the caller may not start is never offered.
    void firstValueFrom(this.api.workflowDefinitions())
      .then((response) => this.definitions.set(response.workflows))
      .catch(() => this.definitions.set([]));

    void this.loadRuns();

    // Polled only while something is unfinished, and at a rate that matches what is actually
    // changing. A list that refreshes forever is a request every few seconds for the life of the
    // tab on a page where nothing is happening.
    let sinceLastPoll = 0;

    const poll = setInterval(() => {
      sinceLastPoll += POLL_MS;

      if (this.progressingCount() > 0) {
        sinceLastPoll = 0;
        void this.loadRuns(true);
        return;
      }

      // Only approvals left. Ask rarely - a decision made in another tab should still show up,
      // but it is not worth a request every four seconds for up to a day.
      if (this.waitingCount() > 0 && sinceLastPoll >= WAITING_POLL_MS) {
        sinceLastPoll = 0;
        void this.loadRuns(true);
      }
    }, POLL_MS);

    inject(DestroyRef).onDestroy(() => clearInterval(poll));
  }

  protected use(example: { input: string; workflow: string }): void {
    this.input = example.input;
    this.workflow = example.workflow;
  }

  protected setFilter(value: string): void {
    this.filter.set(value);
    void this.loadRuns();
  }

  /**
   * @param quiet true for the background poll, so the refresh indicator does not flicker every
   * few seconds on a list somebody is reading.
   */
  protected async loadRuns(quiet = false): Promise<void> {
    if (!quiet) {
      this.loadingRuns.set(true);
      this.listProblem.set(null);
    }

    try {
      const response = await firstValueFrom(this.api.workflowRuns(this.filter() || undefined));
      this.runs.set(response.runs);
      this.listProblem.set(null);
    } catch (error: unknown) {
      // A failure to list must not disturb the form above it - starting a run is this page's
      // primary job and does not depend on the list. But swallowing it entirely meant an
      // unreachable API rendered as "No runs yet", which tells the reader something false about
      // their own data. The list is cleared and the reason is reported beside it.
      this.runs.set([]);
      this.listProblem.set(toProblem(error));
    } finally {
      this.loadingRuns.set(false);
    }
  }

  protected async start(): Promise<void> {
    if (this.busy() || !this.input.trim()) {
      return;
    }

    this.busy.set(true);
    this.problem.set(null);

    try {
      const started = await firstValueFrom(
        this.api.startWorkflow(this.input, this.workflow || undefined),
      );

      await this.router.navigate(['/workflows', started.workflowId]);
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.busy.set(false);
    }
  }
}
