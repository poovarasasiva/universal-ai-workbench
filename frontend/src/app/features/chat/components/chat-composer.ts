import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  input,
  model,
  output,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { IconComponent } from '../../../shared/ui/icon';

/** The message box. It grows with the text, and its button stops an answer while one is coming. */
@Component({
  selector: 'app-chat-composer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, IconComponent],
  template: `
    <div class="box">
      <textarea
        #field
        rows="1"
        [(ngModel)]="draft"
        (keydown.enter)="onEnter($event)"
        placeholder="Ask anything about your data"
        aria-label="Message"
        aria-keyshortcuts="Enter"
      ></textarea>

      @if (busy()) {
        <button type="button" class="secondary action" (click)="stopped.emit()" aria-label="Stop answering">
          <app-icon name="stop" [size]="13" />
        </button>
      } @else {
        <button type="button" class="action" [disabled]="!draft().trim()" (click)="submit()" aria-label="Send message">
          <app-icon name="arrowUp" [size]="18" />
        </button>
      }
    </div>
  `,
  styleUrl: './chat-composer.css',
})
export class ChatComposer {
  readonly busy = input(false);
  readonly draft = model('');
  readonly send = output<string>();
  readonly stopped = output<void>();

  private readonly field = viewChild.required<ElementRef<HTMLTextAreaElement>>('field');

  focus(): void {
    this.field().nativeElement.focus();
  }

  protected onEnter(event: Event): void {
    const keyboard = event as KeyboardEvent;

    // Shift+Enter is a newline; Enter during IME composition only confirms the characters.
    if (keyboard.shiftKey || keyboard.isComposing) {
      return;
    }

    keyboard.preventDefault();
    this.submit();
  }

  protected submit(): void {
    const text = this.draft();

    if (!text.trim() || this.busy()) {
      return;
    }

    this.draft.set('');
    this.send.emit(text);
  }
}
