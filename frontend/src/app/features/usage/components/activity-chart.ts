import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { Bucket, OUTCOMES, Outcome, niceTicks } from '../data/activity';

/**
 * Stacked columns of audit events by outcome over time: gridlines, a hover crosshair with a
 * tooltip, a legend that hides series, and a table of the same numbers.
 */
@Component({
  selector: 'app-activity-chart',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './activity-chart.html',
  styleUrl: './activity-chart.css',
})
export class ActivityChart {
  readonly buckets = input.required<readonly Bucket[]>();
  /** What one column covers, e.g. "per hour". */
  readonly interval = input('');

  protected readonly outcomes = OUTCOMES;
  protected readonly table = signal(false);
  protected readonly hover = signal<number | null>(null);
  private readonly hidden = signal<ReadonlySet<Outcome>>(new Set());

  protected readonly shown = computed(() => OUTCOMES.filter((o) => !this.hidden().has(o.key)));

  protected readonly legend = computed(() =>
    OUTCOMES.map((outcome) => ({
      ...outcome,
      on: !this.hidden().has(outcome.key),
      total: this.buckets().reduce((sum, bucket) => sum + bucket[outcome.key], 0),
    })),
  );

  /** The axis follows the visible series, so hiding a large one lets the small ones be read. */
  private readonly peak = computed(() =>
    Math.max(0, ...this.buckets().map((b) => this.shown().reduce((sum, o) => sum + b[o.key], 0))),
  );
  protected readonly ticks = computed(() => niceTicks(this.peak()));
  protected readonly max = computed(() => this.ticks()[this.ticks().length - 1]);
  protected readonly empty = computed(() => this.peak() === 0);

  /** Label every Nth column, keeping to about eight labels. */
  protected readonly labelEvery = computed(() => Math.ceil(this.buckets().length / 8));

  protected readonly tip = computed(() => {
    const index = this.hover();
    const bucket = index === null ? undefined : this.buckets()[index];

    if (index === null || !bucket) {
      return null;
    }

    // Beside the hovered column, on whichever side has room.
    const centre = ((index + 0.5) / this.buckets().length) * 100;
    return { bucket, centre, flip: centre > 60 };
  });

  protected toggle(key: Outcome): void {
    this.hidden.update((current) => {
      const next = new Set(current);

      if (!next.delete(key)) {
        next.add(key);
      }

      return next;
    });
  }
}
