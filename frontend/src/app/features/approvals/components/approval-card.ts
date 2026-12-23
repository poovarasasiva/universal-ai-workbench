import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, input, model, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PendingApproval } from '../../../core/api.types';
import { IconComponent } from '../../../shared/ui/icon';
import { RiskIndicatorComponent } from '../../capabilities/risk-indicator';
import { prettyJson } from '../data/pretty';
import { wordingFor } from '../data/wording';

/** One held action, asked as a plain question, with the exact arguments one click away. */
@Component({
  selector: 'app-approval-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, RouterLink, IconComponent, RiskIndicatorComponent],
  templateUrl: './approval-card.html',
  styleUrl: './approval-card.css',
})
export class ApprovalCard {
  readonly approval = input.required<PendingApproval>();
  readonly busy = input(false);
  readonly editing = input(false);
  readonly draft = model('');
  readonly reason = input('');

  readonly reasonChange = output<string>();
  readonly decided = output<boolean>();
  readonly editRequested = output<void>();
  readonly editCancelled = output<void>();
  readonly editSaved = output<void>();

  protected readonly argumentsText = computed(() => prettyJson(this.approval().arguments));
  protected readonly wording = computed(() => wordingFor(this.approval()));
  protected readonly moreNeeded = computed(
    () => this.approval().approvalsRequired - this.approval().approvalsRecorded > 1,
  );
}
