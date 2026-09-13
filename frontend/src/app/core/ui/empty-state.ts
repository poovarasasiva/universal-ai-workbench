import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { IconComponent, IconName } from './icon';

/**
 * What a screen shows when it has nothing to show.
 *
 * An empty list is a moment of doubt - the reader cannot tell "nothing here yet" from "this is
 * broken" or "still loading". So an empty state needs three things, and this component makes it
 * awkward to omit any of them: what is missing, why it might be missing, and what to do next.
 */
@Component({
  selector: 'app-empty-state',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <div class="empty">
      @if (icon(); as name) {
        <span class="glyph"><app-icon [name]="name" [size]="20" /></span>
      }

      <p class="title">{{ title() }}</p>

      @if (detail()) {
        <p class="detail">{{ detail() }}</p>
      }

      <ng-content />
    </div>
  `,
  styles: [
    `
      .glyph {
        display: grid;
        place-items: center;
        width: 40px;
        height: 40px;
        margin-bottom: var(--s1);
        border-radius: 50%;
        background: var(--surface-hover);
        color: var(--text-subtlest);
      }

      .title {
        margin: 0;
        color: var(--text);
        font-weight: 600;
      }

      .detail {
        margin: 0;
        max-width: 46ch;
        color: var(--text-subtle);
        font-size: 13px;
      }
    `,
  ],
})
export class EmptyStateComponent {
  readonly title = input.required<string>();
  readonly detail = input<string | null>(null);
  readonly icon = input<IconName | null>(null);
}
