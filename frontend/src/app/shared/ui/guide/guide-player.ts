import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  input,
  linkedSignal,
  signal,
} from '@angular/core';
import { motionReduced } from '../../../core/motion';
import { Guide, GuideStep } from '../../guides/guide.model';
import { IconComponent } from '../icon';
import { GuideDemo } from './guide-demo';

/** Time left to read a step after its last action. */
const LINGER_MS = 2200;
const MIN_STEP_MS = 4500;

/**
 * Plays a guide like a short looping product demo, drawn in HTML so it follows the theme and
 * stays sharp at any size. Loops until paused; stays still when animation is switched off.
 */
@Component({
  selector: 'app-guide-player',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, GuideDemo],
  templateUrl: './guide-player.html',
  styleUrl: './guide-player.css',
})
export class GuidePlayer {
  readonly guide = input.required<Guide>();

  protected readonly index = linkedSignal({ source: this.guide, computation: () => 0 });
  /** Autoplays unless the viewer switched animation off in the profile menu. */
  protected readonly playing = signal(!motionReduced());
  protected readonly step = computed(() => this.guide().steps[this.index()]);
  protected readonly duration = computed(() => durationOf(this.step()));

  constructor() {
    effect((onCleanup) => {
      const count = this.guide().steps.length;

      if (!this.playing() || count < 2) {
        return;
      }

      const timer = setTimeout(() => this.index.update((i) => (i + 1) % count), this.duration());
      onCleanup(() => clearTimeout(timer));
    });
  }

  /** Jumps to a step without changing whether the demo is playing. */
  protected go(index: number): void {
    this.index.set(index);
  }
}

/** A step lasts until its latest action has finished, plus time to read it. */
function durationOf(step: GuideStep): number {
  const ends = step.blocks.flatMap((block) => {
    const at = block.at ?? 0;

    switch (block.kind) {
      case 'input':
        return [at + 1600, block.send?.tap ?? 0];
      case 'checks':
        return [at + block.items.length * 900];
      case 'row':
      case 'panel':
        return [at, ...block.items.map((item) => item.tap ?? 0)];
      case 'columns':
        return [at, ...block.columns.flatMap((column) => column.items.map((item) => item.tap ?? 0))];
      default:
        return [at + 600];
    }
  });

  return Math.max(MIN_STEP_MS, Math.max(...ends) + LINGER_MS);
}
