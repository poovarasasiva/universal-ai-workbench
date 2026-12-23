import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';
import { ActivityItem } from '../../../core/chat-stream';
import { IconComponent } from '../../../shared/ui/icon';
import { ChatStage } from '../chat-stage';
import { progressFor } from '../data/progress';
import { REASSURANCES, THINKING_VERBS } from '../data/thinking-verbs';
import { ThinkingMark } from './thinking-mark';

const VERB_MS = 2600;

/**
 * The wait, made legible: the whole usual flow from the start, the current step moving, and a
 * clock. The verb is decoration; the stages are ticked only by real events.
 */
@Component({
  selector: 'app-progress-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, ThinkingMark],
  templateUrl: './progress-panel.html',
  styleUrl: './progress-panel.css',
})
export class ProgressPanel {
  readonly live = input.required<readonly ActivityItem[]>();
  readonly hasText = input(false);
  readonly stage = input.required<ChatStage>();
  readonly elapsed = input(0);

  private readonly tick = signal(Math.floor(Math.random() * THINKING_VERBS.length));
  protected readonly verb = computed(() => THINKING_VERBS[this.tick() % THINKING_VERBS.length]);
  protected readonly stages = computed(() => progressFor(this.live(), this.hasText()));

  protected readonly clock = computed(() => {
    const seconds = this.elapsed();
    return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
  });

  protected readonly reassurance = computed(() => {
    const seconds = this.elapsed();
    const band = REASSURANCES.filter((entry) => seconds >= entry.after).at(-1);

    return band ? band.lines[Math.floor(seconds / 12) % band.lines.length] : null;
  });

  constructor() {
    const timer = setInterval(() => this.tick.update((value) => value + 1), VERB_MS);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }
}
