import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';

/** Rotated so a long wait on a local model reads as work, not as a hang. No estimates. */
const REASSURANCES = [
  'The model is working. A local model on CPU takes its time.',
  'Still going. You can leave this page; the run continues.',
  'Nothing is stuck: each step appears as soon as it finishes.',
  'Longer answers simply take longer to write.',
];

/** The live banner above the steps: an orbit, the current step, and a ticking clock. */
@Component({
  selector: 'app-run-progress',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span class="orbit" aria-hidden="true"><i></i><i></i></span>
    <div class="text">
      <strong>{{ step() }}<span class="dots" aria-hidden="true"><b>.</b><b>.</b><b>.</b></span></strong>
      @for (line of [line()]; track line) {
        <span class="line" animate.enter="swap">{{ line }}</span>
      }
    </div>
    <div class="meta">
      <span class="clock" aria-label="Time elapsed">{{ clock() }}</span>
      <span class="mode">{{ mode() }}</span>
    </div>
    <span class="bar" aria-hidden="true"></span>
  `,
  host: { role: 'status', 'aria-live': 'polite' },
  styles: `
    :host {
      position: relative;
      display: flex;
      align-items: center;
      gap: var(--s4);
      margin-bottom: var(--s4);
      padding: var(--s4);
      border: 1px solid color-mix(in srgb, var(--accent) 35%, var(--border));
      border-radius: var(--radius-lg);
      background: var(--accent-subtle);
      overflow: hidden;
    }

    .orbit { position: relative; flex: none; width: 34px; height: 34px; }
    .orbit i { position: absolute; inset: 0; border: 3px solid transparent; border-top-color: var(--accent); border-radius: 50%; animation: turn 1s linear infinite; }
    .orbit i + i { inset: 7px; border-top-color: var(--accent-2); animation-duration: 0.7s; animation-direction: reverse; }
    @keyframes turn { to { transform: rotate(360deg); } }

    .text { display: flex; flex: 1; flex-direction: column; min-width: 0; }
    .text strong { color: var(--accent-text); }
    .line { color: var(--text-subtle); font-size: 12.5px; }
    .swap { animation: swap var(--slow) var(--ease); }
    @keyframes swap { from { opacity: 0; transform: translateY(6px); } }

    .dots b { animation: blink 1.2s infinite; }
    .dots b:nth-child(2) { animation-delay: 0.2s; }
    .dots b:nth-child(3) { animation-delay: 0.4s; }
    @keyframes blink { 0%, 60%, 100% { opacity: 0.2; } 30% { opacity: 1; } }

    .meta { display: flex; flex: none; flex-direction: column; align-items: flex-end; }
    .clock { font: 700 18px var(--font-mono); font-variant-numeric: tabular-nums; }
    .mode { color: var(--text-subtlest); font-size: 11.5px; }

    .bar {
      position: absolute;
      inset: auto 0 0 0;
      height: 3px;
      background: linear-gradient(90deg, transparent, var(--accent), var(--accent-2), transparent);
      background-size: 50% 100%;
      background-repeat: no-repeat;
      animation: slide 1.6s linear infinite;
    }
    @keyframes slide { from { background-position: -100% 0; } to { background-position: 200% 0; } }
  `,
})
export class RunProgress {
  readonly step = input.required<string>();
  readonly startedAt = input<string | null>(null);
  readonly mode = input('');

  private readonly opened = Date.now();
  private readonly now = signal(Date.now());

  private readonly seconds = computed(() => {
    const started = this.startedAt();
    const from = started ? Date.parse(started) : this.opened;

    return Math.max(0, Math.floor((this.now() - from) / 1000));
  });

  protected readonly clock = computed(() => {
    const seconds = this.seconds();

    return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
  });

  protected readonly line = computed(
    () => REASSURANCES[Math.floor(this.seconds() / 8) % REASSURANCES.length],
  );

  constructor() {
    const timer = setInterval(() => this.now.set(Date.now()), 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }
}
