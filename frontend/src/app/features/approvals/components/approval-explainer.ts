import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IconComponent, IconName } from '../../../shared/ui/icon';

/** What someone who may not approve sees: the rule, who can, and what they can do instead. */
@Component({
  selector: 'app-approval-explainer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, IconComponent],
  templateUrl: './approval-explainer.html',
  styleUrl: './approval-explainer.css',
})
export class ApprovalExplainer {
  protected readonly steps: readonly { icon: IconName; title: string; detail: string }[] = [
    {
      icon: 'run',
      title: 'You start a run that needs approval',
      detail: 'A cancellation, for example. The run pauses before anything is changed.',
    },
    {
      icon: 'user',
      title: 'An Admin sees it here',
      detail: 'With the exact arguments that will execute, your stated reason, and the risk level.',
    },
    {
      icon: 'verified',
      title: 'The run resumes, or stops',
      detail: 'Either way the decision and its reason are written to the audit trail.',
    },
  ];
}
