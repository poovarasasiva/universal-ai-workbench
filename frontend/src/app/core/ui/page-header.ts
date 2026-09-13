import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * The heading block every screen opens with.
 *
 * Not an abstraction for its own sake: the six screens had six different amounts of space between
 * title, subtitle and content, which is the sort of inconsistency nobody can name but everybody
 * registers as sloppiness. One component makes the rhythm identical by construction.
 *
 * Actions are projected rather than configured, because a header's actions are page-specific and
 * a config object would just be a worse way to write a button.
 */
@Component({
  selector: 'app-page-header',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header>
      <div class="titles">
        <h1>{{ title() }}</h1>
        @if (subtitle()) {
          <p class="subtitle">{{ subtitle() }}</p>
        }
      </div>

      <div class="actions">
        <ng-content />
      </div>
    </header>
  `,
  styles: [
    `
      header {
        display: flex;
        align-items: flex-start;
        justify-content: space-between;
        gap: var(--s4);
        margin-bottom: var(--s5);
      }

      .titles {
        min-width: 0;
      }

      .subtitle {
        margin-bottom: 0;
      }

      .actions {
        display: flex;
        flex: none;
        align-items: center;
        gap: var(--s2);
      }
    `,
  ],
})
export class PageHeaderComponent {
  readonly title = input.required<string>();
  readonly subtitle = input<string | null>(null);
}
