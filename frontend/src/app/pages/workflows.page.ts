import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../core/workbench.api';
import { ProblemDetails, StartedWorkflow, WorkflowDefinition } from '../core/api.types';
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
  imports: [FormsModule],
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

    @if (recent().length > 0) {
      <h2>Started this session</h2>
      <div class="card">
        <table>
          <thead>
            <tr>
              <th>Workflow</th>
              <th>Id</th>
              <th></th>
            </tr>
          </thead>
          <tbody>
            @for (run of recent(); track run.workflowId) {
              <tr>
                <td>{{ run.workflow }}</td>
                <td class="mono dim">{{ run.workflowId }}</td>
                <td>
                  <button class="secondary" (click)="open(run.workflowId)">Open</button>
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `,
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

  constructor() {
    // Loaded from the registry so the list cannot drift from what the deployment actually runs,
    // and so a workflow the caller has no permission to start is never offered.
    firstValueFrom(this.api.workflowDefinitions())
      .then((response) => this.definitions.set(response.workflows))
      .catch(() => this.definitions.set([]));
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
