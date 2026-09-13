import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { IconComponent } from '../../core/ui/icon';
import { ChatStage } from './chat-stage';

/**
 * What the assistant is doing, while it is doing it.
 *
 * Deliberately not a chat message. It is the interface reporting on itself, and rendering that as
 * though the assistant had said "Working..." is both untrue and unreadable - it puts machine
 * status into a transcript a person is reading as speech.
 *
 * The label is swapped as the stage changes and animates on the way in, so a long wait shows
 * movement between real milestones rather than three dots that mean nothing. The elapsed time
 * appears after a few seconds rather than immediately: showing "1s" on every fast answer is
 * noise, and showing nothing during a slow one is where people start wondering if it has hung.
 */
@Component({
  selector: 'app-chat-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <div class="status" role="status" aria-live="polite">
      <span class="glyph" [class.writing]="stage().writing">
        <app-icon [name]="stage().icon" [size]="13" />
      </span>

      <!-- Keyed on the label so Angular replaces the element when the stage changes, which is
           what lets the entry animation run again instead of only on first render. -->
      @if (stage().label; as label) {
        <span class="label" [attr.data-stage]="label">{{ label }}</span>
      }

      <span class="ellipsis"><i></i><i></i><i></i></span>

      @if (elapsed() >= 3) {
        <span class="elapsed">{{ elapsed() }}s</span>
      }

      @if (elapsed() >= 12) {
        <span class="hint">
          &middot; a local model on CPU takes a while; the first call after a restart also loads it
        </span>
      }

      <button type="button" class="subtle small stop" (click)="stopped.emit()">Stop</button>
    </div>
  `,
  styles: [
    `
      .status {
        display: flex;
        align-items: center;
        gap: var(--s2);
        padding: var(--s2) var(--s3);
        background: var(--surface-sunken);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius);
        color: var(--text-subtle);
        font-size: 13px;
      }

      .glyph {
        display: grid;
        place-items: center;
        width: 22px;
        height: 22px;
        flex: none;
        border-radius: 50%;
        background: var(--accent-subtle);
        color: var(--accent-text);
      }

      /* Once tokens are arriving the glyph stops pulsing: the answer itself is now the evidence
         that something is happening, and two things moving at once is fidgety. */
      .glyph:not(.writing) {
        animation: pulse 1.8s var(--ease) infinite;
      }

      @keyframes pulse {
        0%,
        100% {
          transform: scale(1);
          opacity: 1;
        }
        50% {
          transform: scale(1.08);
          opacity: 0.75;
        }
      }

      .label {
        color: var(--text);
        font-weight: 500;
        animation: rise var(--medium) var(--ease);
      }

      @keyframes rise {
        from {
          opacity: 0;
          transform: translateY(3px);
        }
        to {
          opacity: 1;
          transform: none;
        }
      }

      /* ---- The three dots ---- */

      .ellipsis {
        display: inline-flex;
        gap: 3px;
        margin-left: -2px;
      }

      .ellipsis i {
        width: 3px;
        height: 3px;
        border-radius: 50%;
        background: var(--text-subtlest);
        animation: blink 1.4s var(--ease) infinite;
      }

      .ellipsis i:nth-child(2) {
        animation-delay: 0.2s;
      }

      .ellipsis i:nth-child(3) {
        animation-delay: 0.4s;
      }

      @keyframes blink {
        0%,
        60%,
        100% {
          opacity: 0.25;
        }
        30% {
          opacity: 1;
        }
      }

      .elapsed,
      .hint {
        color: var(--text-subtlest);
        font-size: 12px;
      }

      .hint {
        min-width: 0;
      }

      .stop {
        margin-left: auto;
        flex: none;
      }
    `,
  ],
})
export class ChatStatusComponent {
  readonly stage = input.required<ChatStage>();
  readonly elapsed = input(0);

  readonly stopped = output<void>();
}
