import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

/**
 * One figure in the KPI strip: label, value, one line of context and, underneath, either a quota
 * bar (only when there is a limit) or a sparkline (only when there is a history).
 */
@Component({
  selector: 'app-kpi-tile',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="label">{{ label() }}</div>
    <div class="value">{{ value() }}@if (unit()) {<small>{{ unit() }}</small>}</div>
    <div class="context"><ng-content /></div>
    <div class="foot">
      @if (share() !== null) {
        <div class="bar" role="img" [attr.aria-label]="ariaText()">
          <i [class.over]="share()! >= 0.9" [style.width.%]="share()! * 100"></i>
        </div>
      } @else if (points(); as path) {
        <svg viewBox="0 0 100 20" preserveAspectRatio="none" aria-hidden="true">
          <polyline [attr.points]="path" />
        </svg>
      }
    </div>
  `,
  styles: `
    :host { display: flex; flex-direction: column; min-width: 0; padding: var(--s3); background: var(--surface-raised); }
    .label { color: var(--text-subtle); font-size: 12px; font-weight: 600; }
    .value { font: 650 22px/1.3 var(--font-display); white-space: nowrap; }
    small { margin-left: 4px; color: var(--text-subtlest); font-size: 11px; font-weight: 600; }
    .context { overflow: hidden; color: var(--text-subtlest); font-size: 11.5px; white-space: nowrap; text-overflow: ellipsis; }
    .foot { display: flex; align-items: flex-end; height: 22px; margin-top: auto; }
    .bar { width: 100%; height: 6px; margin-bottom: 4px; overflow: hidden; border-radius: 3px; background: var(--surface-pressed); }
    .bar i { display: block; height: 100%; border-radius: 3px; background: var(--accent); }
    .bar i.over { background: var(--danger-bold); }
    svg { width: 100%; height: 20px; }
    polyline { fill: none; stroke: var(--accent); stroke-width: 1.5; vector-effect: non-scaling-stroke; }
  `,
})
export class KpiTile {
  readonly label = input.required<string>();
  readonly value = input.required<string>();
  readonly unit = input('');
  /** 0 to 1 against a limit. Null means there is no limit, so no bar is drawn. */
  readonly share = input<number | null>(null);
  readonly ariaText = input('');
  readonly series = input<readonly number[] | null>(null);

  protected readonly points = computed(() => {
    const series = this.series();

    if (!series || series.length < 2) {
      return null;
    }

    const max = Math.max(1, ...series);
    const step = 100 / (series.length - 1);
    return series.map((v, i) => `${(i * step).toFixed(1)},${(18 - (v / max) * 16).toFixed(1)}`).join(' ');
  });
}
