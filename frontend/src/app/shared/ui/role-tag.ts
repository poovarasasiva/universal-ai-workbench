import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/** A role name in its own colour, so accounts can be told apart at a glance. */
@Component({
  selector: 'app-role-tag',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[attr.data-role]': 'role()' },
  template: `{{ role() }}`,
  styles: `
    :host {
      display: inline-block;
      padding: 0 7px;
      border-radius: var(--radius-pill);
      background: var(--surface-pressed);
      color: var(--text-subtle);
      font-size: 11px;
      font-weight: 650;
      line-height: 17px;
    }
    :host([data-role='Admin']) {
      background: var(--discovery-surface);
      color: var(--discovery-text);
    }
    :host([data-role='Analyst']) {
      background: var(--info-surface);
      color: var(--info-text);
    }
    :host([data-role='Support']) {
      background: var(--success-surface);
      color: var(--success-text);
    }
    :host([data-role='Viewer']) {
      background: var(--warning-surface);
      color: var(--warning-text);
    }
  `,
})
export class RoleTag {
  readonly role = input.required<string>();
}
