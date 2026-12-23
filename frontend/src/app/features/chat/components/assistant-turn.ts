import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { Message } from '../../../core/conversation';
import { IconComponent } from '../../../shared/ui/icon';
import { BrandMarkComponent } from '../../../layout/brand/brand-mark';
import { ChatStage } from '../chat-stage';
import { StepSummary } from './step-summary';
import { StreamingText } from './streaming-text';
import { ProgressPanel } from './progress-panel';

/** One answer: live progress, the text as it types, then what was done to produce it. */
@Component({
  selector: 'app-assistant-turn',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, BrandMarkComponent, StepSummary, StreamingText, ProgressPanel],
  templateUrl: './assistant-turn.html',
  styleUrl: './assistant-turn.css',
})
export class AssistantTurn {
  readonly message = input.required<Message>();
  /** The live buffer while streaming, the stored text afterwards. */
  readonly text = input.required<string>();
  readonly streaming = input(false);
  readonly stage = input.required<ChatStage>();
  readonly elapsed = input(0);
}
