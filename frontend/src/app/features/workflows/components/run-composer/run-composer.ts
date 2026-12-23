import { ChangeDetectionStrategy, Component, computed, input, model, output } from '@angular/core';
import { IconComponent } from '../../../../shared/ui/icon';
import { AgentProfile } from '../../data/agents.data';

/** The goal box: examples for the chosen agent only, and a start button that waits for a goal. */
@Component({
  selector: 'app-run-composer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  templateUrl: './run-composer.html',
  styleUrl: './run-composer.css',
})
export class RunComposer {
  readonly agent = input.required<AgentProfile>();
  readonly goal = model('');
  readonly busy = input(false);
  readonly start = output<void>();

  protected readonly ready = computed(
    () => this.goal().trim().length > 0 && !this.busy() && !this.agent().unavailable,
  );

  protected submit(): void {
    if (this.ready()) {
      this.start.emit();
    }
  }
}
