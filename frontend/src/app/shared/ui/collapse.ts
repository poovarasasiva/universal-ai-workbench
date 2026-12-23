import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/** Content that slides open and shut. Closed content is inert, so it cannot be focused or read. */
@Component({
  selector: 'app-collapse',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[class.open]': 'open()', '[attr.inert]': "open() ? null : ''" },
  template: `<div><ng-content /></div>`,
  styles: `
    :host {
      display: grid;
      grid-template-rows: 0fr;
      transition: grid-template-rows var(--medium) var(--ease);
    }
    :host(.open) {
      grid-template-rows: 1fr;
    }
    div {
      min-height: 0;
      overflow: hidden;
    }
  `,
})
export class Collapse {
  readonly open = input(false);
}
