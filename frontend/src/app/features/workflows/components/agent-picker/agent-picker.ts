import { ChangeDetectionStrategy, Component, input, model } from '@angular/core';
import { IconComponent } from '../../../../shared/ui/icon';
import { AgentProfile } from '../../data/agents.data';

export interface AgentChoice extends AgentProfile {
  readonly name: string;
  readonly tools: readonly string[];
  readonly approval: boolean;
  readonly permission: string | null;
}

/** The agents this caller may start, as one list. The detail panel explains the chosen one. */
@Component({
  selector: 'app-agent-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  templateUrl: './agent-picker.html',
  styleUrl: './agent-picker.css',
})
export class AgentPicker {
  readonly choices = input.required<readonly AgentChoice[]>();
  /** Selected workflow name; empty means "let the platform choose". */
  readonly selected = model('');
}
