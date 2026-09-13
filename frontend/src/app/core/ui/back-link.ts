import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IconComponent } from './icon';

/**
 * Navigation back up one level.
 *
 * A real link, not a button that calls history.back(). The difference matters: this can be
 * middle-clicked, opened in a new tab, and read by a screen reader as the destination it goes to
 * rather than as "back" - and it goes to the right place even when the reader arrived from a
 * bookmark, where there is no history to go back through.
 *
 * The arrow shifts left on hover. A small thing, but it is the difference between a link that
 * acknowledges the pointer and one that ignores it.
 */
@Component({
  selector: 'app-back-link',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, IconComponent],
  template: `
    <a [routerLink]="to()">
      <app-icon name="back" [size]="14" />
      <span>{{ label() }}</span>
    </a>
  `,
  styles: [
    `
      :host {
        display: block;
        margin-bottom: var(--s3);
      }

      a {
        display: inline-flex;
        align-items: center;
        gap: var(--s2);
        padding: var(--s1) var(--s2);
        margin-left: calc(var(--s2) * -1);
        border-radius: var(--radius);
        color: var(--text-subtle);
        font-size: 13px;
        font-weight: 500;
        transition:
          background-color var(--fast) var(--ease),
          color var(--fast) var(--ease);
      }

      a:hover {
        background: var(--surface-hover);
        color: var(--text);
        text-decoration: none;
      }

      a app-icon {
        transition: transform var(--fast) var(--ease);
      }

      a:hover app-icon {
        transform: translateX(-2px);
      }
    `,
  ],
})
export class BackLinkComponent {
  readonly to = input.required<string | unknown[]>();
  readonly label = input('Back');
}
