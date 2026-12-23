import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  effect,
  input,
  model,
  viewChild,
} from '@angular/core';
import { IconComponent } from '../icon';

/**
 * A modal built on the native <dialog>, which supplies focus trapping, Escape and the
 * backdrop for free. `open` is two-way: <app-modal [(open)]="showing" heading="...">.
 */
@Component({
  selector: 'app-modal',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <dialog
      #dialog
      [style.width]="width()"
      (close)="open.set(false)"
      (click)="onBackdrop($event)"
      [attr.aria-label]="heading()"
    >
      @if (open()) {
        <div class="sheet">
          <header>
            <h2>{{ heading() }}</h2>
            <button type="button" class="subtle small icon-only" (click)="open.set(false)" aria-label="Close">
              <app-icon name="close" [size]="16" />
            </button>
          </header>
          <div class="body"><ng-content /></div>
        </div>
      }
    </dialog>
  `,
  styleUrl: './modal.css',
})
export class Modal {
  readonly open = model(false);
  readonly heading = input.required<string>();
  readonly width = input('min(760px, calc(100vw - 32px))');

  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  constructor() {
    effect(() => {
      const element = this.dialog().nativeElement;
      const open = this.open();

      // jsdom has no showModal, so tests fall back to the open attribute.
      if (open && !element.open) {
        element.showModal ? element.showModal() : element.setAttribute('open', '');
      } else if (!open && element.open) {
        element.close ? element.close() : element.removeAttribute('open');
      }
    });
  }

  protected onBackdrop(event: MouseEvent): void {
    if (event.target === this.dialog().nativeElement) {
      this.open.set(false);
    }
  }
}
