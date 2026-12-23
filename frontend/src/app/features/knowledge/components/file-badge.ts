import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { extensionOf } from '../upload-rules';

/** A file-type tile. The colour is a second cue; the letters carry the meaning. */
@Component({
  selector: 'app-file-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `{{ label() }}`,
  host: { '[attr.data-kind]': 'label()', 'aria-hidden': 'true' },
  styles: `
    :host {
      display: grid;
      place-items: center;
      flex: none;
      width: 38px;
      height: 44px;
      border-radius: var(--radius-sm) var(--radius) var(--radius-sm) var(--radius-sm);
      background: var(--info-surface);
      color: var(--info-text);
      font: 700 10px var(--font-mono);
    }

    :host([data-kind='PDF']) {
      background: var(--danger-surface);
      color: var(--danger-text);
    }
    :host([data-kind='CSV']) {
      background: var(--success-surface);
      color: var(--success-text);
    }
    :host([data-kind='JSON']) {
      background: var(--warning-surface);
      color: var(--warning-text);
    }
    :host([data-kind='MD']) {
      background: var(--discovery-surface);
      color: var(--discovery-text);
    }
  `,
})
export class FileBadge {
  readonly name = input.required<string>();

  protected readonly label = computed(
    () => extensionOf(this.name()).slice(1, 5).toUpperCase() || 'TXT',
  );
}
