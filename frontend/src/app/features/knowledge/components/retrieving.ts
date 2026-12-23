import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { IconComponent, IconName } from '../../../shared/ui/icon';

const STAGES: readonly { icon: IconName; label: string; from: number }[] = [
  { icon: 'search', label: 'Searching', from: 0 },
  { icon: 'document', label: 'Reading passages', from: 2 },
  { icon: 'chat', label: 'Writing the answer', from: 5 },
];

/**
 * Shown while a question is in flight. The API reports no progress, so the stages follow the
 * usual timing; the elapsed seconds and moving bar show it is still alive on a slow model.
 */
@Component({
  selector: 'app-retrieving',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <div role="status">
      <ol>
        @for (stage of stages; track stage.label) {
          <li [class.on]="$index === current()" [class.done]="$index < current()">
            <span class="orb">
              <app-icon [name]="$index < current() ? 'check' : stage.icon" [size]="15" />
            </span>
            {{ stage.label }}
          </li>
        }
      </ol>
      <div class="bar"><i></i></div>
      <p>
        {{ seconds() }}s elapsed
        @if (seconds() >= 12) {
          · a local model can take a few minutes, it is still working
        }
      </p>
      @for (width of widths; track width) {
        <div class="skeleton line" [style.width.%]="width"></div>
      }
    </div>
  `,
  styles: `
    ol {
      display: flex;
      justify-content: space-between;
      gap: var(--s2);
      margin: 0 0 var(--s3);
      padding: 0;
      list-style: none;
    }
    li {
      display: flex;
      align-items: center;
      gap: var(--s2);
      color: var(--text-subtlest);
      font-size: 12.5px;
      font-weight: 600;
    }
    li.on {
      color: var(--text);
    }
    li.done {
      color: var(--success-text);
    }
    .orb {
      position: relative;
      display: grid;
      place-items: center;
      width: 32px;
      height: 32px;
      border-radius: 50%;
      background: var(--surface-sunken);
    }
    li.on .orb {
      background: var(--accent-subtle);
      color: var(--accent-text);
    }
    li.on .orb::after {
      content: '';
      position: absolute;
      inset: -3px;
      border: 2px solid transparent;
      border-top-color: var(--accent);
      border-radius: 50%;
      animation: spin 0.8s linear infinite;
    }
    .bar {
      height: 4px;
      overflow: hidden;
      border-radius: var(--radius-pill);
      background: var(--surface-pressed);
    }
    .bar i {
      display: block;
      width: 35%;
      height: 100%;
      border-radius: inherit;
      background: var(--grad);
      animation: slide 1.2s ease-in-out infinite;
    }
    p {
      margin: var(--s2) 0 var(--s3);
      color: var(--text-subtlest);
      font-size: 12px;
    }
    .line {
      height: 11px;
      margin-top: var(--s2);
    }
    @keyframes spin {
      to {
        rotate: 360deg;
      }
    }
    @keyframes slide {
      from {
        translate: -100% 0;
      }
      to {
        translate: 290% 0;
      }
    }
  `,
})
export class Retrieving {
  protected readonly stages = STAGES;
  protected readonly widths = [92, 78, 85, 54];
  protected readonly seconds = signal(0);
  protected readonly current = computed(() =>
    STAGES.filter((stage) => this.seconds() >= stage.from).length - 1,
  );

  constructor() {
    const timer = setInterval(() => this.seconds.update((value) => value + 1), 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }
}
