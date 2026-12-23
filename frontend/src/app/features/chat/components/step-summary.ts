import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  resource,
  signal,
} from '@angular/core';
import { AuditEntry, ChatResult } from '../../../core/api.types';
import { ActivityItem } from '../../../core/chat-stream';
import { IconComponent } from '../../../shared/ui/icon';
import { AnswerDetails } from '../data/answer-details';
import { lookedUp, modelFor, stepsFor, toolsFor } from '../data/steps';
import { ToolCard } from './tool-card';

/**
 * Under each answer: the model, the tools and the time at a glance, and on request why each tool
 * was used, what went in and what came out. An answer with nothing looked up says so on the closed
 * line, because it reads exactly like one that did.
 */
@Component({
  selector: 'app-step-summary',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, ToolCard],
  templateUrl: './step-summary.html',
  styleUrl: './step-summary.css',
})
export class StepSummary {
  readonly live = input.required<readonly ActivityItem[]>();
  /** Undefined until the audit trail has been read. */
  readonly audit = input<readonly AuditEntry[]>();
  readonly result = input<ChatResult>();

  private readonly details = inject(AnswerDetails);

  protected readonly open = signal(false);
  protected readonly steps = computed(() => stepsFor(this.live(), this.audit() ?? []));
  protected readonly tools = computed(() => toolsFor(this.live(), this.audit() ?? []));
  protected readonly model = computed(() => modelFor(this.live()) ?? this.result()?.modelId ?? null);

  /** Fetched the first time the details are opened, never before. */
  private readonly purposes = resource({
    params: () => (this.open() ? true : undefined),
    loader: () => this.details.purposeByName(),
  });
  protected readonly trace = resource({
    params: () => (this.open() ? this.result()?.correlationId || undefined : undefined),
    loader: ({ params }) => this.details.trace(params),
  });

  /** Each call with its purpose and, matched in order by name, its recorded input and output. */
  protected readonly calls = computed(() => {
    const purposes = this.purposes.hasValue() ? this.purposes.value() : null;
    const records = [...(this.trace.hasValue() ? this.trace.value()!.steps : [])];

    return this.tools().map((tool) => {
      const at = records.findIndex((record) => record.name === tool.name);

      return {
        ...tool,
        purpose: purposes?.get(tool.name) ?? '',
        trace: at >= 0 ? records.splice(at, 1)[0] : undefined,
      };
    });
  });

  protected readonly unverified = computed(
    () => this.audit() !== undefined && !lookedUp(this.live(), this.audit() ?? []),
  );

  protected readonly worked = computed(() => {
    const result = this.result();
    return result ? seconds(result.durationMs) : 'Stopped early';
  });

  protected readonly seconds = seconds;
}

function seconds(ms: number): string {
  return ms < 1000 ? `${ms}ms` : `${(ms / 1000).toFixed(ms < 10_000 ? 1 : 0)}s`;
}
