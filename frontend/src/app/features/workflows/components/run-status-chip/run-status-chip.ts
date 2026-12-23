import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { BadgeComponent } from '../../../../shared/ui/badge';
import { lookFor, statusLabel } from '../../data/run-status';

/** A run's status, looking the same in the list and on the run page. */
@Component({
  selector: 'app-run-status-chip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [BadgeComponent],
  template: `
    @let state = look();
    <app-badge [tone]="state.tone" [icon]="state.icon" [attr.title]="state.meaning">
      {{ label() }}
    </app-badge>
  `,
  styles: `:host { display: inline-flex; white-space: nowrap; }`,
})
export class RunStatusChip {
  readonly status = input.required<string>();

  protected readonly look = computed(() => lookFor(this.status()));
  protected readonly label = computed(() => statusLabel(this.status()));
}
