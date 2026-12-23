import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { GUIDES, GuideKey } from '../../guides/guides';
import { Guide } from '../../guides/guide.model';
import { IconComponent } from '../icon';
import { Modal } from '../modal/modal';
import { TooltipDirective } from '../tooltip/tooltip.directive';
import { GuidePlayer } from './guide-player';

/** The "i" beside a title. Opens the animated walkthrough for that screen. */
@Component({
  selector: 'app-guide-button',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, Modal, TooltipDirective, GuidePlayer],
  template: `
    <button
      type="button"
      class="plain trigger"
      appTooltip="How it works"
      [attr.aria-label]="guide().title"
      (click)="open.set(true)"
    >
      <app-icon name="info" [size]="17" />
    </button>

    <app-modal [(open)]="open" [heading]="guide().title" width="min(900px, calc(100vw - 24px))">
      <!-- Recreated on every open, so the clip always starts from step one. -->
      @if (open()) {
        @defer (on immediate) {
          <app-guide-player [guide]="guide()" />
        }
      }
    </app-modal>
  `,
  styles: `
    :host { display: inline-flex; }

    .trigger {
      width: 28px;
      height: 28px;
      border-radius: 50%;
      color: var(--text-subtlest);
      justify-content: center;
    }

    .trigger:hover {
      color: var(--accent-text);
      background: var(--accent-subtle) !important;
    }
  `,
})
export class GuideButton {
  readonly key = input.required<GuideKey>();

  protected readonly open = signal(false);
  protected readonly guide = computed<Guide>(() => GUIDES[this.key()]);
}
