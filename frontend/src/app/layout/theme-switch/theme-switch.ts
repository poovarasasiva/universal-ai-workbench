import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Theme, ThemePreference } from '../../core/theme';
import { IconComponent, IconName } from '../../shared/ui/icon';
import { TooltipDirective } from '../../shared/ui/tooltip/tooltip.directive';

interface Option {
  readonly value: ThemePreference;
  readonly label: string;
  readonly icon: IconName;
}

const OPTIONS: readonly Option[] = [
  { value: 'light', label: 'Light', icon: 'light' },
  { value: 'dark', label: 'Dark', icon: 'dark' },
  { value: 'system', label: 'Match system', icon: 'system' },
];

/**
 * Light, dark, or follow the system: three explicit choices, with a thumb that slides to the
 * chosen one.
 */
@Component({
  selector: 'app-theme-toggle',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, TooltipDirective],
  template: `
    <div class="track" role="radiogroup" aria-label="Colour theme" [style.--at]="position()">
      <span class="thumb" aria-hidden="true"></span>
      @for (option of options; track option.value) {
        <button
          type="button"
          role="radio"
          class="plain segment"
          [class.picked]="theme.preference() === option.value"
          [attr.aria-checked]="theme.preference() === option.value"
          [attr.aria-label]="option.label"
          [appTooltip]="option.label"
          tooltipSide="bottom"
          (click)="theme.set(option.value)"
        >
          <app-icon [name]="option.icon" [size]="15" />
        </button>
      }
    </div>
  `,
  styles: `
    .track {
      position: relative;
      display: flex;
      padding: 3px;
      border: 1px solid var(--border);
      border-radius: var(--radius-pill);
      background: var(--surface-sunken);
    }

    .thumb {
      position: absolute;
      top: 3px;
      left: 3px;
      width: 30px;
      height: 28px;
      border-radius: var(--radius-pill);
      background: var(--grad);
      box-shadow: var(--glow);
      transform: translateX(calc(var(--at) * 30px));
      transition: transform var(--medium) var(--spring);
    }

    .segment {
      position: relative;
      width: 30px;
      height: 28px;
      justify-content: center;
      color: var(--text-subtlest);
      border-radius: var(--radius-pill);
    }

    .segment:hover { color: var(--text) !important; }
    .segment.picked, .segment.picked:hover { color: var(--on-accent) !important; }
  `,
})
export class ThemeToggleComponent {
  protected readonly theme = inject(Theme);
  protected readonly options = OPTIONS;
  protected readonly position = computed(() =>
    OPTIONS.findIndex((option) => option.value === this.theme.preference()),
  );
}
