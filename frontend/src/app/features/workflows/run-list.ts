import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { DatePipe } from '@angular/common';
import { Router } from '@angular/router';
import { inject } from '@angular/core';
import { WorkflowRunSummary } from '../../core/api.types';
import { IconComponent } from '../../core/ui/icon';
import { BadgeComponent } from '../../core/ui/badge';
import { EmptyStateComponent } from '../../core/ui/empty-state';
import { lookFor } from './run-status';

/**
 * The list of runs.
 *
 * Its own component because the workflows page was doing three jobs - starting a run, listing
 * runs, and polling - in one 373-line file. A list that renders what it is given and raises an
 * event when a row is clicked can be read, and changed, without understanding the rest.
 */
@Component({
  selector: 'app-run-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, IconComponent, BadgeComponent, EmptyStateComponent],
  template: `
    @if (runs().length === 0) {
      @if (loading()) {
        <div class="card skeleton-list">
          @for (row of [1, 2, 3]; track row) {
            <div class="skeleton-row">
              <span class="skeleton" style="width:22%;height:14px"></span>
              <span class="skeleton" style="width:44%;height:14px"></span>
              <span class="skeleton" style="width:12%;height:14px"></span>
            </div>
          }
        </div>
      } @else if (filtered()) {
        <app-empty-state
          icon="filter"
          title="No runs with that status"
          detail="Nothing matches the filter you have selected. Try All."
        />
      } @else {
        <app-empty-state
          icon="workflows"
          title="No runs yet"
          detail="Start one above. It keeps going if you close the browser - a run is persisted, not held in this tab."
        />
      }
    } @else {
      <div class="card table-card">
        <table>
          <thead>
            <tr>
              <th>Workflow</th>
              <th>Request</th>
              <th>Status</th>
              <th>Steps</th>
              <th>Started</th>
              <th>Took</th>
              <th class="sr-only">Actions</th>
            </tr>
          </thead>
          <tbody>
            @for (run of runs(); track run.id) {
              <tr
                class="run"
                tabindex="0"
                role="link"
                [attr.aria-label]="'Open run ' + run.workflow"
                (click)="open(run.id)"
                (keydown.enter)="open(run.id)"
                (keydown.space)="open(run.id)"
              >
                <td class="mono name">{{ run.workflow }}</td>

                <td class="request">
                  <div class="text">{{ run.input }}</div>
                  @if (run.error) {
                    <div class="error">{{ run.error }}</div>
                  }
                </td>

                <td>
                  <app-badge [tone]="lookFor(run.status).tone" [icon]="lookFor(run.status).icon">
                    {{ run.status }}
                  </app-badge>
                </td>

                <td class="dim">
                  {{ run.stepCount }}
                  @if (run.toolCallCount > 0) {
                    <span class="dim">&middot; {{ run.toolCallCount }} calls</span>
                  }
                </td>

                <td class="dim nowrap">{{ run.createdAt | date: 'd MMM, HH:mm' }}</td>

                <td class="dim nowrap">
                  @if (run.abandoned) {
                    <span
                      class="unknown"
                      title="The run was abandoned, so how long it ran is not known."
                      >&mdash;</span
                    >
                  } @else {
                    {{ duration(run) }}
                  }
                </td>

                <td class="go">
                  <app-icon name="chevronRight" [size]="15" />
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    }
  `,
  styles: [
    `
      .table-card {
        padding: 0;
        overflow: hidden;
      }

      tr.run {
        cursor: pointer;
      }

      tr.run:hover {
        background: var(--surface-hover);
      }

      tr.run .name {
        color: var(--text);
        font-weight: 600;
        white-space: nowrap;
      }

      .request {
        max-width: 40ch;
      }

      .request .text {
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }

      .request .error {
        margin-top: 2px;
        color: var(--danger-text);
        font-size: 11.5px;
        line-height: 1.4;
      }

      .nowrap {
        white-space: nowrap;
      }

      .unknown {
        cursor: help;
      }

      /* The chevron appears on hover: a column of them on every row is visual noise, and its
         absence would leave the row looking unclickable. */
      .go {
        width: 32px;
        color: var(--text-subtlest);
        text-align: right;
      }

      .go app-icon {
        opacity: 0;
        transition:
          opacity var(--fast) var(--ease),
          transform var(--fast) var(--ease);
      }

      tr.run:hover .go app-icon,
      tr.run:focus-visible .go app-icon {
        opacity: 1;
        transform: translateX(2px);
      }

      /* ---- Loading ---- */

      .skeleton-list {
        padding: var(--s3) var(--s4);
      }

      .skeleton-row {
        display: flex;
        gap: var(--s4);
        padding: var(--s3) 0;
        border-bottom: 1px solid var(--border-subtle);
      }

      .skeleton-row:last-child {
        border-bottom: none;
      }
    `,
  ],
})
export class RunListComponent {
  private readonly router = inject(Router);

  readonly runs = input.required<readonly WorkflowRunSummary[]>();
  readonly loading = input(false);

  /** Whether a status filter is active, so the empty state can say which emptiness this is. */
  readonly filtered = input(false);

  readonly opened = output<string>();

  protected readonly lookFor = lookFor;

  protected open(id: string): void {
    this.opened.emit(id);
    void this.router.navigate(['/workflows', id]);
  }

  /** How long a run took, or has been going. */
  protected duration(run: WorkflowRunSummary): string {
    const started = new Date(run.startedAt ?? run.createdAt).getTime();
    const ended = run.completedAt ? new Date(run.completedAt).getTime() : Date.now();
    const seconds = Math.max(0, Math.round((ended - started) / 1000));

    return seconds < 60 ? `${seconds}s` : `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
  }
}
