import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  linkedSignal,
  signal,
} from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ProblemDetails, WorkflowDefinition, WorkflowRunSummary } from '../../core/api.types';
import { toProblem } from '../../core/problem';
import { WorkbenchApi } from '../../core/workbench.api';
import { IconComponent } from '../../shared/ui/icon';
import { PageHeaderComponent } from '../../shared/ui/page-header';
import { AgentDetail } from './components/agent-detail/agent-detail';
import { AgentChoice, AgentPicker } from './components/agent-picker/agent-picker';
import { RunComposer } from './components/run-composer/run-composer';
import { RunListComponent } from './components/run-list/run-list';
import { AUTOMATIC, profileFor } from './data/agents.data';
import { ACTIVE_STATUSES, isProgressing } from './data/run-status';
import { WorkflowCatalog } from './data/workflow-catalog';

/** How often the list refreshes while a run is moving under its own power. */
const POLL_MS = 4000;

/** Slower when the only unfinished runs are waiting on a person. */
const WAITING_POLL_MS = 30_000;

/** Starting a run, and finding the ones already started. A run is started, not awaited. */
@Component({
  selector: 'app-workflows',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[class.fill]': "tab() === 'start'" },
  imports: [
    IconComponent,
    PageHeaderComponent,
    AgentPicker,
    AgentDetail,
    RunComposer,
    RunListComponent,
  ],
  templateUrl: './workflows.page.html',
  styleUrl: './workflows.page.css',
})
export class WorkflowsPage {
  private readonly api = inject(WorkbenchApi);
  private readonly router = inject(Router);
  private readonly catalog = inject(WorkflowCatalog);

  protected readonly workflow = signal('');
  /** Cleared when the agent changes, so one agent's example never reaches another. */
  protected readonly goal = linkedSignal({ source: this.workflow, computation: () => '' });

  protected readonly busy = signal(false);
  protected readonly problem = signal<ProblemDetails | null>(null);
  /** Null until the list arrives, so a partial list of agents is never shown. */
  protected readonly definitions = signal<readonly WorkflowDefinition[] | null>(null);
  protected readonly definitionsProblem = signal<ProblemDetails | null>(null);
  protected readonly runs = signal<readonly WorkflowRunSummary[]>([]);
  /** False only until the first answer for the current filter, so polls never flash a skeleton. */
  protected readonly loaded = signal(false);
  protected readonly refreshing = signal(false);
  protected readonly filter = signal('');
  protected readonly listProblem = signal<ProblemDetails | null>(null);

  protected readonly filters = [
    { label: 'All', value: '' },
    { label: 'Active', value: 'active' },
    { label: 'Completed', value: 'Completed' },
    { label: 'Failed', value: 'Failed' },
  ];

  protected readonly tab = signal<'start' | 'runs'>('start');

  protected readonly choices = computed<readonly AgentChoice[]>(() => [
    { ...AUTOMATIC, name: '', tools: [], approval: false, permission: null },
    ...(this.definitions() ?? [])
      .map((definition) => ({
        ...profileFor(definition.name, definition.description),
        name: definition.name,
        tools: definition.capabilities,
        approval: definition.supportsHumanApproval,
        permission: definition.requiredPermission,
      }))
      // Agents this deployment cannot run sink to the end.
      .sort((a, b) => Number(!!a.unavailable) - Number(!!b.unavailable)),
  ]);

  protected readonly agent = computed(
    () => this.choices().find((choice) => choice.name === this.workflow()) ?? this.choices()[0],
  );

  private readonly activeCount = computed(
    () => this.runs().filter((run) => ACTIVE_STATUSES.includes(run.status)).length,
  );
  protected readonly progressingCount = computed(
    () => this.runs().filter((run) => isProgressing(run.status)).length,
  );
  protected readonly waitingCount = computed(() => this.activeCount() - this.progressingCount());

  /** Only the newest list request may write, so a slow one cannot overwrite a newer filter. */
  private request = 0;

  constructor() {
    void this.loadDefinitions();
    void this.loadRuns();

    let sinceLastPoll = 0;

    const poll = setInterval(() => {
      sinceLastPoll += POLL_MS;

      // A hidden tab has no reader, so it spends none of the request budget.
      if (
        !document.hidden &&
        (this.progressingCount() > 0 ||
          (this.waitingCount() > 0 && sinceLastPoll >= WAITING_POLL_MS))
      ) {
        sinceLastPoll = 0;
        void this.loadRuns(true);
      }
    }, POLL_MS);

    inject(DestroyRef).onDestroy(() => clearInterval(poll));
  }

  protected async loadDefinitions(): Promise<void> {
    this.definitionsProblem.set(null);

    try {
      this.definitions.set(await this.catalog.definitions());
    } catch (error: unknown) {
      this.definitionsProblem.set(toProblem(error));
    }
  }

  protected setFilter(value: string): void {
    if (value === this.filter()) {
      return;
    }

    this.filter.set(value);
    this.runs.set([]);
    this.loaded.set(false);
    void this.loadRuns();
  }

  /** @param quiet true for the background poll, so nothing flickers under a reader. */
  protected async loadRuns(quiet = false): Promise<void> {
    const request = ++this.request;

    if (!quiet) {
      this.refreshing.set(true);
    }

    try {
      const response = await firstValueFrom(this.api.workflowRuns(this.filter() || undefined));

      if (request === this.request) {
        this.runs.set(response.runs);
        this.listProblem.set(null);
      }
    } catch (error: unknown) {
      // An unreachable API must not read as "No runs yet".
      if (request === this.request) {
        this.runs.set([]);
        this.listProblem.set(toProblem(error));
      }
    } finally {
      if (request === this.request) {
        this.refreshing.set(false);
        this.loaded.set(true);
      }
    }
  }

  protected async start(): Promise<void> {
    if (this.busy() || !this.goal().trim()) {
      return;
    }

    this.busy.set(true);
    this.problem.set(null);

    try {
      const started = await firstValueFrom(
        this.api.startWorkflow(this.goal(), this.workflow() || undefined),
      );

      await this.router.navigate(['/workflows', started.workflowId]);
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.busy.set(false);
    }
  }
}
