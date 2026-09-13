import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Theme, ThemePreference } from '../core/theme';
import { IconComponent, IconName } from '../core/ui/icon';

/**
 * Light, dark, or follow the system.
 *
 * Three explicit options rather than a two-state switch. A switch cannot express "follow the
 * system", so an app that offers one must either drop that behaviour or hide it - and hiding it
 * is why so many apps appear to forget the setting, or override a deliberate choice at sunset.
 *
 * A segmented control rather than a menu: three options, always visible, one click to any of them.
 */
@Component({
  selector: 'app-theme-toggle',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <div class="segmented" role="radiogroup" aria-label="Colour theme">
      @for (option of options; track option.value) {
        <button
          type="button"
          role="radio"
          class="segment"
          [class.picked]="theme.preference() === option.value"
          [attr.aria-checked]="theme.preference() === option.value"
          [attr.aria-label]="option.label"
          [title]="option.label"
          (click)="theme.set(option.value)"
        >
          <app-icon [name]="option.icon" [size]="14" />
        </button>
      }
    </div>
  `,
  styles: [
    `
      .segmented {
        display: inline-flex;
        gap: 2px;
        padding: 2px;
        background: var(--surface-hover);
        border-radius: var(--radius);
      }

      button.segment {
        width: 26px;
        height: 24px;
        padding: 0;
        background: transparent;
        color: var(--text-subtlest);
        border-radius: var(--radius-sm);
        transition:
          background-color var(--fast) var(--ease),
          color var(--fast) var(--ease);
      }

      button.segment:hover:not(:disabled) {
        background: transparent;
        color: var(--text);
      }

      button.segment:active:not(:disabled) {
        transform: none;
      }

      button.segment.picked {
        background: var(--surface-raised);
        color: var(--text);
        box-shadow: var(--shadow-raised);
      }
    `,
  ],
})
export class ThemeToggleComponent {
  protected readonly theme = inject(Theme);

  protected readonly options: readonly {
    value: ThemePreference;
    label: string;
    icon: IconName;
  }[] = [
    { value: 'light', label: 'Light', icon: 'light' },
    { value: 'dark', label: 'Dark', icon: 'dark' },
    { value: 'system', label: 'Match system', icon: 'system' },
  ];
}
