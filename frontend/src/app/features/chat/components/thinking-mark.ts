import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * The thinking mark: a breathing core inside a stretching comet ring, with three satellites
 * travelling at different speeds, so no two moments of a long wait look the same.
 */
@Component({
  selector: 'app-thinking-mark',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <svg [attr.width]="size()" [attr.height]="size()" viewBox="0 0 48 48" aria-hidden="true">
      <circle class="track" cx="24" cy="24" r="19" />
      <g class="spin"><circle class="arc" cx="24" cy="24" r="19" /></g>
      <g class="sat one"><circle cx="24" cy="12" r="2.6" /></g>
      <g class="sat two"><circle cx="24" cy="36" r="2" /></g>
      <g class="sat three"><circle cx="36" cy="24" r="1.5" /></g>
      <rect class="core" x="19" y="19" width="10" height="10" rx="3.5" />
    </svg>
  `,
  styles: `
    :host { display: inline-flex; flex: none; line-height: 0; }
    g, rect { transform-origin: 24px 24px; }
    .track { fill: none; stroke: var(--border); stroke-width: 2.5; }
    .arc {
      fill: none;
      stroke: var(--accent);
      stroke-width: 3;
      stroke-linecap: round;
      stroke-dasharray: 20 100;
      animation: stretch 2.2s var(--ease) infinite;
    }
    .spin { animation: turn 1.6s linear infinite; }
    .sat { fill: var(--accent-2); }
    .one { animation: turn 2.3s cubic-bezier(0.6, 0.1, 0.4, 0.9) infinite; }
    .two { animation: turn 3.1s linear infinite reverse; opacity: 0.75; }
    .three { animation: turn 4.4s var(--ease) infinite; opacity: 0.55; }
    .core { fill: var(--accent); animation: breathe 1.8s ease-in-out infinite; }

    @keyframes turn { to { transform: rotate(360deg); } }
    @keyframes stretch {
      0%, 100% { stroke-dasharray: 8 112; }
      50% { stroke-dasharray: 70 50; }
    }
    @keyframes breathe {
      0%, 100% { transform: rotate(0) scale(0.6); }
      50% { transform: rotate(90deg) scale(1); }
    }
  `,
})
export class ThinkingMark {
  readonly size = input(32);
}
