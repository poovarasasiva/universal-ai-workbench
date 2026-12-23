import { motionReduced } from '../../../core/motion';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';

const TAIL_OPACITY = [0.75, 0.5, 0.25];
const TAIL_SLICE = 4;

/**
 * Text that types out at a steady pace however unevenly it arrives. The pace rises with the
 * backlog, so it never falls far behind, and it always finishes. Text that was already complete
 * when this was created is shown at once.
 *
 * <app-streaming-text [text]="answer" [live]="streaming" />
 */
@Component({
  selector: 'app-streaming-text',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `{{ settled() }}@for (part of tail(); track $index) {<span [style.opacity]="part.opacity">{{ part.text }}</span>}@if (typing()) {<span class="caret" aria-hidden="true"></span>}`,
  styles: `
    :host { display: block; white-space: pre-wrap; overflow-wrap: anywhere; line-height: 1.65; }
    .caret {
      display: inline-block;
      width: 7px;
      height: 1.05em;
      margin-left: 2px;
      vertical-align: text-bottom;
      border-radius: 2px;
      background: var(--accent);
      animation: blink 1s steps(2, start) infinite;
    }
    @keyframes blink { to { visibility: hidden; } }
  `,
})
export class StreamingText {
  readonly text = input.required<string>();
  readonly live = input(false);

  private readonly shown = signal(0);
  private initialised = false;
  private frame = 0;
  private last = 0;
  private carry = 0;

  protected readonly typing = computed(() => this.live() || this.shown() < this.text().length);

  private readonly tailStart = computed(() =>
    this.typing() ? Math.max(0, this.shown() - TAIL_OPACITY.length * TAIL_SLICE) : this.shown(),
  );
  protected readonly settled = computed(() => this.text().slice(0, this.tailStart()));
  protected readonly tail = computed(() => {
    const visible = this.text().slice(this.tailStart(), this.shown());

    return TAIL_OPACITY.map((opacity, index) => ({
      opacity,
      text: visible.slice(index * TAIL_SLICE, (index + 1) * TAIL_SLICE),
    })).filter((part) => part.text);
  });

  constructor() {
    effect(() => {
      const length = this.text().length;
      const live = this.live();
      const still =
        motionReduced() ||
        typeof requestAnimationFrame !== 'function';

      untracked(() => {
        const first = !this.initialised;
        this.initialised = true;

        if (still || (first && !live) || this.shown() > length) {
          this.shown.set(length);
        } else if (!this.frame && this.shown() < length) {
          this.last = performance.now();
          this.frame = requestAnimationFrame(this.step);
        }
      });
    });

    inject(DestroyRef).onDestroy(() => cancelAnimationFrame(this.frame));
  }

  private readonly step = (now: number): void => {
    const length = this.text().length;
    const backlog = length - this.shown();
    const perSecond = this.live() ? Math.max(40, backlog * 3) : Math.max(220, backlog * 5);
    const elapsed = Math.min(100, Math.max(0, now - this.last));

    this.last = now;
    this.carry += (perSecond * elapsed) / 1000;
    const advance = Math.floor(this.carry);
    this.carry -= advance;

    if (advance > 0) {
      this.shown.set(Math.min(length, this.shown() + advance));
    }

    this.frame = this.shown() < length ? requestAnimationFrame(this.step) : 0;
  };
}
