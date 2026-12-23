import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { GuideKey } from '../guides/guides';
import { GuideButton } from './guide/guide-button';

/**
 * The compact heading every screen opens with: title, the "how it works" button, one line of
 * context and the page's actions.
 */
@Component({
  selector: 'app-page-header',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [GuideButton],
  template: `
    <header>
      <div class="titles">
        <div class="line">
          <h1>{{ title() }}</h1>
          @if (guide(); as key) {
            <app-guide-button [key]="key" />
          }
        </div>
        @if (subtitle()) {
          <p>{{ subtitle() }}</p>
        }
      </div>

      <div class="actions">
        <ng-content />
      </div>
    </header>
  `,
  styles: `
    header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--s4);
      margin-bottom: var(--s5);
    }

    .titles { min-width: 0; }
    .line { display: flex; align-items: center; gap: var(--s2); }
    h1 { margin: 0; }
    p { margin: 2px 0 0; max-width: 90ch; color: var(--text-subtle); font-size: 13px; }
    .actions { display: flex; flex: none; align-items: center; gap: var(--s2); }
  `,
})
export class PageHeaderComponent {
  readonly title = input.required<string>();
  readonly subtitle = input<string | null>(null);
  readonly guide = input<GuideKey | null>(null);
}
