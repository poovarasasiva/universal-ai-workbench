import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { IconComponent } from '../../shared/ui/icon';
import { riskLook } from './risk';

/**
 * A risk level, shown as a severity you can compare at a glance.
 *
 * Three redundant signals: the phrase, the colour, and four segments of which the filled ones
 * show severity. Redundancy is the point - the bar is readable without colour, the phrase is
 * readable without either, and the tooltip explains what the level actually means for someone who
 * has not memorised the scale.
 */
@Component({
  selector: 'app-risk-indicator',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <span class="risk" [class]="'r' + look().severity" [title]="look().meaning">
      <app-icon [name]="look().icon" [size]="12" />
      <span class="label">{{ look().label }}</span>

      <span class="bar" aria-hidden="true">
        @for (segment of segments; track segment) {
          <span class="seg" [class.on]="segment <= look().severity"></span>
        }
      </span>
    </span>
  `,
  styles: [
    `
      .risk {
        display: inline-flex;
        align-items: center;
        gap: var(--s2);
        white-space: nowrap;
      }

      .label {
        font-size: 12.5px;
        font-weight: 600;
      }

      .bar {
        display: inline-flex;
        gap: 2px;
      }

      .seg {
        width: 5px;
        height: 10px;
        border-radius: 1px;
        background: var(--border);
      }

      /* Colour comes from the severity class, so the icon, the text and the bar always agree. */
      .r0 {
        color: var(--success-text);
      }
      .r1 {
        color: var(--info-text);
      }
      .r2 {
        color: var(--warning-text);
      }
      .r3 {
        color: var(--danger-text);
      }

      .seg.on {
        background: currentColor;
      }
    `,
  ],
})
export class RiskIndicatorComponent {
  readonly risk = input.required<string>();

  protected readonly segments = [0, 1, 2, 3];
  protected readonly look = computed(() => riskLook(this.risk()));
}
