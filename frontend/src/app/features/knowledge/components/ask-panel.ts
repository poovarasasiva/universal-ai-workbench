import { ChangeDetectionStrategy, Component, input, model, output } from '@angular/core';
import { IconComponent } from '../../../shared/ui/icon';
import { EXAMPLE_QUESTIONS } from '../data/knowledge.data';

@Component({
  selector: 'app-ask-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  templateUrl: './ask-panel.html',
  styleUrl: './ask-panel.css',
})
export class AskPanel {
  readonly question = model('');
  readonly busy = input(false);
  readonly ask = output<void>();

  protected readonly examples = EXAMPLE_QUESTIONS;

  protected submit(event?: Event): void {
    const keyboard = event as KeyboardEvent | undefined;

    if (keyboard?.shiftKey) {
      return;
    }

    keyboard?.preventDefault();

    if (!this.busy() && this.question().trim()) {
      this.ask.emit();
    }
  }

  protected use(example: string): void {
    this.question.set(example);
    this.submit();
  }
}
