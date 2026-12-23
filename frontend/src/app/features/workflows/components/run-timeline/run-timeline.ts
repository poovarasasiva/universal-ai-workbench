import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { IconComponent } from '../../../../shared/ui/icon';
import { StepState, TimelineStep } from '../../data/expected-steps.data';

const LABELS: Record<StepState, string> = {
  done: 'completed',
  failed: 'failed',
  active: 'working',
  pending: 'up next',
};

/** The run's steps as a timeline, including the ones that have not started yet. */
@Component({
  selector: 'app-run-timeline',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <ol>
      @for (step of steps(); track step.key) {
        <li class="rise" [class]="step.state" [style.--i]="$index">
          <span class="node">
            @switch (step.state) {
              @case ('done') {
                <app-icon name="check" [size]="13" />
              }
              @case ('failed') {
                <app-icon name="close" [size]="13" />
              }
              @case ('active') {
                <span class="spinner" aria-hidden="true"></span>
              }
              @default {
                <span class="dot" aria-hidden="true"></span>
              }
            }
          </span>
          <div class="body">
            <div class="name">{{ step.name }}</div>
            <div class="actor">{{ step.actor }}</div>
            @if (step.summary) {
              <div class="summary">{{ step.summary }}</div>
            }
            @if (step.state === 'active') {
              <div class="shimmer" aria-hidden="true"></div>
            }
          </div>
          <div class="outcome">
            <span class="state">{{ labels[step.state] }}</span>
            @if (step.durationMs > 0) {
              <div class="ms">{{ (step.durationMs / 1000).toFixed(1) }}s</div>
            }
          </div>
        </li>
      }
    </ol>
  `,
  styleUrl: './run-timeline.css',
})
export class RunTimeline {
  readonly steps = input.required<readonly TimelineStep[]>();
  protected readonly labels = LABELS;
}
