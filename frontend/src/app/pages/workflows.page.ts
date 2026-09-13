import { Component, DestroyRef, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../core/workbench.api';
import {
  ProblemDetails,
  StartedWorkflow,
  WorkflowDefinition,
  WorkflowRunSummary,
} from '../core/api.types';

/** Statuses that mean a run is still going, so the list knows when to keep polling. */
const ACTIVE = ['Pending', 'Running', 'WaitingForApproval'];
import { toProblem } from '../core/conversation';

/**
 * Starting a workflow.
 *
 * A run is started, not awaited: the API returns 202 with an id because a multi-agent run takes
 * minutes, which is far longer than any sensible HTTP timeout. Navigating to the detail page is
 * the honest representation of that - the work continues whether or not this tab stays open.
 */
@Component({
  selector: 'app-workflows',
  imports: [FormsModule, DatePipe],
  template: `
    <h1>Workflows</h1>
    <p class="subtitle">
      Workflows run in the background and are polled. Leaving this page, or closing the browser,
      does not stop one &mdash; state is persisted, so a run survives the process that started it.
    </p>

    <div class="card">
      <div class="field">
        <label for="workflow">Workflow</label>
        <select id="workflow" [(ngModel)]="workflow">
          <option value="">Choose automatically from the request</option>
          @for (definition of definitions(); track definition.name) {
            <option [value]="definition.name">{{ definition.name }}</option>
          }
        </select>

        @if (selected(); as definition) {
          <p class="dim" style="margin:6px 0 0;font-size:12px">
            {{ definition.description }}
            @if (definition.supportsHumanApproval) {
              &middot; <strong>can pause for approval</strong>
            }
          </p>
        }
      </div>

      <div class="field">
        <label for="input">Request</label>
        <textarea
          id="input"
          [(ngModel)]="input"
          placeholder="Why did customer Acme Industrial have authentication failures yesterday?"
        ></textarea>
      </div>

      <div class="row">
        <button (click)="start()" [disabled]="busy() || !input.trim()">
          {{ busy() ? 'Starting...' : 'Start run' }}
        </button>

        @for (example of examples; track example.input) {
          <button
            class="secondary"
            style="font-size:0.82rem"
            (click)="input = example.input; workflow = example.workflow"
          >
            {{ example.label }}
          </button>
        }
      </div>
    </div>

    @if (problem(); as failure) {
      <div class="notice error">
        <strong>{{ failure.title }}</strong>
        <div>{{ failure.detail }}</div>
        @if (failure.code === 'rate_limit.exceeded') {
          <div class="dim" style="margin-top:0.3rem">
            Starting a run draws on a small burst budget. Polling an existing run does not.
          </div>
        }
      </div>
    }

    <div class="card-head" style="margin-top:32px">
      <h2 style="margin:0">Runs</h2>

      <div class="row">
        @for (option of filters; track option.value) {
          <button
            class="secondary small"
            [class.picked]="filter() === option.value"
            (click)="setFilter(option.value)"
          >
            {{ option.label }}
          </button>
        }
        <button class="subtle small" (click)="loadRuns()" [disabled]="loadingRuns()">
          {{ loadingRuns() ? 'Refreshing...' : 'Refresh' }}
        </button>
      </div>
    </div>

    @if (activeCount() > 0) {
      <p class="dim" style="margin:-4px 0 12px;font-size:12px">
        {{ activeCount() }} still running &mdash; this list refreshes itself every few seconds.
      </p>
    }

    @if (runs().length === 0) {
      <div class="empty">
        @if (loadingRuns()) {
          Loading&hellip;
        } @else if (filter()) {
          No runs with that status.
        } @else {
          No runs yet. Start one above &mdash; it keeps going if you close the browser.
        }
      </div>
    } @else {
      <div class="card" style="padding:0;overflow:hidden">
        <table>
          <thead>
            <tr>
              <th>Workflow</th>
              <th>Request</th>
              <th>Status</th>
              <th>Steps</th>
              <th>Started</th>
              <th>Took</th>
              <th></th>
            </tr>
          </thead>
          <tbody>
            @for (run of runs(); track run.id) {
              <tr class="run" (click)="open(run.id)" tabindex="0" (keydown.enter)="open(run.id)">
                <td class="mono name">{{ run.workflow }}</td>
                <td class="request">
                  {{ run.input }}
                  @if (run.error) {
                    <div class="dim err">{{ run.error }}</div>
                  }
                </td>
                <td>
                  <span class="badge" [class]="statusClass(run.status)">{{ run.status }}</span>
                </td>
                <td class="dim">
                  {{ run.stepCount }}
                  @if (run.toolCallCount > 0) {
                    <span class="dim"> &middot; {{ run.toolCallCount }} calls</span>
                  }
                </td>
                <td class="dim">{{ run.createdAt | date: 'd MMM, HH:mm' }}</td>
                <td class="dim">
                  @if (run.abandoned) {
                    <span class="unknown" title="The run was abandoned, so how long it ran is not known.">
                      &mdash;
                    </span>
                  } @else {
                    {{ duration(run) }}
                  }
                </td>
                <td><button class="secondary small">Open</button></td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `,
  styles: [
    `
      button.small.picked {
        background: var(--b400);
        color: #fff;
      }

      tr.run {
        cursor: pointer;
      }

      tr.run .name {
        font-weight: 600;
        color: var(--text);
        white-space: nowrap;
      }

      .request {
        max-width: 38ch;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }

      .unknown {
        cursor: help;
      }

      .err {
        margin-top: 2px;
        font-size: 11.5px;
        color: var(--r500);
        white-space: normal;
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
  protected readonly recent = signal<StartedWorkflow[]>([]);
  protected readonly definitions = signal<WorkflowDefinition[]>([]);
  protected readonly runs = signal<WorkflowRunSummary[]>([]);
  protected readonly loadingRuns = signal(false);
  protected readonly filter = signal<string>('');

  protected readonly filters = [
    { label: 'All', value: '' },
    { label: 'Active', value: 'active' },
    { label: 'Completed', value: 'Completed' },
    { label: 'Failed', value: 'Failed' },
  ];

  private poll?: ReturnType<typeof setInterval>;

  constructor() {
    // Loaded from the registry so the list cannot drift from what the deployment actually runs,
    // and so a workflow the caller has no permission to start is never offered.
    firstValueFrom(this.api.workflowDefinitions())
      .then((response) => this.definitions.set(response.workflows))
      .catch(() => this.definitions.set([]));

    void this.loadRuns();

    // Polled only while something is actually running - see loadRuns. A list that refreshes
    // forever is a request every few seconds for the life of the tab, for a page where nothing
    // is changing.
    this.poll = setInterval(() => {
      if (this.activeCount() > 0) {
        void this.loadRuns(true);
      }
    }, 4000);

    inject(DestroyRef).onDestroy(() => {
      if (this.poll) {
        clearInterval(this.poll);
      }
    });
  }

  protected activeCount(): number {
    return this.runs().filter((run) => ACTIVE.includes(run.status)).length;
  }

  protected setFilter(value: string): void {
    this.filter.set(value);
    void this.loadRuns();
  }

  protected statusClass(status: string): string {
    switch (status) {
      case 'Completed':
        return 'ok';
      case 'Failed':
        return 'danger';
      case 'Cancelled':
        return '';
      case 'WaitingForApproval':
        return 'warn';
      default:
        return 'running';
    }
  }

  /**
   * How long a run took, or has been going.
   *
   * An abandoned run has no honest duration. Its completedAt is when reconciliation noticed the
   * row, which for these five was hours after the process died - so the subtraction would report
   * work that never happened, and report it in the same column, the same way, as a genuinely slow
   * run. A dash and a tooltip say less and are true.
   */
  protected duration(run: WorkflowRunSummary): string {
    if (run.abandoned) {
      return '';
    }

    const started = new Date(run.startedAt ?? run.createdAt).getTime();
    const ended = run.completedAt ? new Date(run.completedAt).getTime() : Date.now();
    const seconds = Math.max(0, Math.round((ended - started) / 1000));

    if (seconds < 60) {
      return `${seconds}s`;
    }

    return `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
  }

  /**
   * @param quiet true for the background poll, so the refresh indicator does not flicker every
   * few seconds on a list the user is reading.
   */
  protected async loadRuns(quiet = false): Promise<void> {
    if (!quiet) {
      this.loadingRuns.set(true);
    }

    try {
      const response = await firstValueFrom(this.api.workflowRuns(this.filter() || undefined));
      this.runs.set(response.runs);
    } catch {
      // A failure to list must not disturb the form above it: starting a run is the page's
      // primary job and does not depend on the list.
      this.runs.set([]);
    } finally {
      this.loadingRuns.set(false);
    }
  }

  /** The chosen workflow, so its description can be shown beneath the selector. */
  protected selected(): WorkflowDefinition | undefined {
    return this.definitions().find((definition) => definition.name === this.workflow);
  }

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

  protected async start(): Promise<void> {
    this.busy.set(true);
    this.problem.set(null);

    try {
      const started = await firstValueFrom(
        this.api.startWorkflow(this.input, this.workflow || undefined),
      );

      this.recent.update((runs) => [started, ...runs]);
      await this.router.navigate(['/workflows', started.workflowId]);
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected open(id: string): void {
    void this.router.navigate(['/workflows', id]);
  }
}
