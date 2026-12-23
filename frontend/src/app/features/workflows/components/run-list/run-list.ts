import { ChangeDetectionStrategy, Component, inject, input, output } from '@angular/core';
import { Router } from '@angular/router';
import { WorkflowRunSummary } from '../../../../core/api.types';
import { elapsedBetween, formatDuration } from '../../../../core/duration';
import { EmptyStateComponent } from '../../../../shared/ui/empty-state';
import { IconComponent } from '../../../../shared/ui/icon';
import { profileFor } from '../../data/agents.data';
import { RunStatusChip } from '../run-status-chip/run-status-chip';

/** The list of runs: renders what it is given and opens a row. */
@Component({
  selector: 'app-run-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, EmptyStateComponent, RunStatusChip],
  templateUrl: './run-list.html',
  styleUrl: './run-list.css',
})
export class RunListComponent {
  private readonly router = inject(Router);

  readonly runs = input.required<readonly WorkflowRunSummary[]>();
  readonly loading = input(false);
  /** Whether a status filter is active, so the empty state can say which emptiness this is. */
  readonly filtered = input(false);

  readonly opened = output<string>();

  protected readonly profileFor = profileFor;

  protected open(id: string): void {
    this.opened.emit(id);
    void this.router.navigate(['/workflows', id]);
  }

  /** Falls back to createdAt so a queued run still shows how long it has waited. */
  protected duration(run: WorkflowRunSummary): string {
    return elapsedBetween(run.startedAt ?? run.createdAt, run.completedAt, run.abandoned) ?? '';
  }

  protected ago(iso: string): string {
    const seconds = (Date.now() - new Date(iso).getTime()) / 1000;

    if (seconds < 60) {
      return 'just now';
    }

    if (seconds < 86_400) {
      return `${formatDuration(seconds).split(' ')[0]} ago`;
    }

    return `${Math.floor(seconds / 86_400)}d ago`;
  }

  protected exact(iso: string): string {
    return new Date(iso).toLocaleString();
  }
}
