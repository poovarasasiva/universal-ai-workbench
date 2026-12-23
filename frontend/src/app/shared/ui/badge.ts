import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { IconComponent, IconName } from './icon';

/** The five things a badge can mean. Anything outside this set needs a new tone, not a colour. */
export type BadgeTone = 'neutral' | 'success' | 'warning' | 'danger' | 'info' | 'running';

/**
 * A status badge.
 *
 * Exists as a component because status appeared on five screens with five slightly different
 * spellings of the same CSS, and they had already drifted - one used uppercase, one did not, two
 * disagreed about which colour "failed" was. Status is exactly the kind of thing that must look
 * identical everywhere, because people learn the colour before they read the word.
 *
 * The optional icon is what makes it accessible: colour alone is not a distinction for a
 * colour-blind reader, and a tick beside "Completed" is legible to everyone.
 */
@Component({
  selector: 'app-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <span class="badge" [class]="tone()">
      @if (icon(); as name) {
        <app-icon [name]="name" [size]="11" [class.spin]="spinning()" />
      }
      <ng-content />
    </span>
  `,
  styles: [
    `
      :host {
        display: inline-flex;
      }
    `,
  ],
})
export class BadgeComponent {
  readonly tone = input<BadgeTone>('neutral');
  readonly icon = input<IconName | null>(null);

  /** A running badge spins its icon, because "Running" that never moves reads as stuck. */
  protected readonly spinning = computed(() => this.icon() === 'running');
}
