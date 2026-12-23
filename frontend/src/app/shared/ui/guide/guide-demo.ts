import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  afterRenderEffect,
  inject,
  input,
  signal,
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { motionReduced } from '../../../core/motion';
import { GuideStep } from '../../guides/guide.model';
import { IconComponent, IconName } from '../icon';

/** How long the cursor takes to travel to what it is about to click. */
const TRAVEL_MS = 650;

const SCREENS: readonly IconName[] = ['chat', 'knowledge', 'workflows', 'approvals', 'capabilities', 'chart'];

/**
 * A miniature of the app that acts out one step: blocks appear on cue, text types itself and a
 * cursor clicks things. Everything comes from the step's data. With animation off it shows the
 * finished frame.
 */
@Component({
  selector: 'app-guide-demo',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, NgTemplateOutlet],
  templateUrl: './guide-demo.html',
  styleUrl: './guide-demo.css',
  host: { '[class.still]': 'still', 'aria-hidden': 'true' },
})
export class GuideDemo {
  readonly step = input.required<GuideStep>();
  readonly screen = input.required<IconName>();

  protected readonly screens = SCREENS;
  protected readonly still = motionReduced();
  protected readonly cursor = signal<{ x: number; y: number } | null>(null);
  protected readonly clicks = signal(0);

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  constructor() {
    afterRenderEffect((onCleanup) => {
      this.step();

      if (this.still) {
        return;
      }

      const timers: ReturnType<typeof setTimeout>[] = [];
      const root = this.host.nativeElement;

      root.querySelectorAll<HTMLElement>('[data-tap]').forEach((target) => {
        const tap = Number(target.dataset['tap']);

        timers.push(
          setTimeout(() => this.moveTo(target), Math.max(0, tap - TRAVEL_MS)),
          setTimeout(() => {
            target.classList.add('pressed');
            this.clicks.update((count) => count + 1);
          }, tap),
        );
      });

      onCleanup(() => {
        timers.forEach(clearTimeout);
        this.clicks.set(0);
      });
    });
  }

  private moveTo(target: HTMLElement): void {
    const stage = this.host.nativeElement.getBoundingClientRect();
    const box = target.getBoundingClientRect();

    this.cursor.set({
      x: box.left - stage.left + box.width * 0.6,
      y: box.top - stage.top + box.height * 0.6,
    });
  }
}
