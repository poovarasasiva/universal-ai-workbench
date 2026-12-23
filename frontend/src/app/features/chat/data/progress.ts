import { ActivityItem } from '../../../core/chat-stream';

export type StageState = 'pending' | 'active' | 'done' | 'skipped' | 'failed';

export interface ProgressStage {
  readonly key: 'check' | 'choose' | 'tool' | 'write';
  readonly label: string;
  readonly state: StageState;
}

/**
 * The usual flow of a turn, listed up front. A stage is only ticked by an event the platform
 * published, or by text arriving; nothing here advances on a timer.
 */
export function progressFor(live: readonly ActivityItem[], hasText: boolean): ProgressStage[] {
  const guard = live.filter((item) => item.kind === 'guardrail');
  const model = live.filter((item) => item.kind === 'model');
  const tools = live.filter((item) => item.kind !== 'guardrail' && item.kind !== 'model');
  const open = (items: readonly ActivityItem[]) => items.some((item) => item.status === 'started');

  const checked =
    hasText || model.length > 0 || tools.length > 0 || (guard.length > 0 && !open(guard));
  const chosen = hasText || tools.length > 0;

  const tool: StageState = open(tools)
    ? 'active'
    : tools.some((item) => item.status === 'failed' || item.status === 'denied')
      ? 'failed'
      : tools.length > 0
        ? 'done'
        : hasText
          ? 'skipped'
          : 'pending';

  const running = [...tools].reverse().find((item) => item.status === 'started') ?? tools.at(-1);

  return [
    { key: 'check', label: 'Check the request', state: checked ? 'done' : 'active' },
    {
      key: 'choose',
      label: 'Choose tools',
      state: chosen ? 'done' : checked && model.length > 0 ? 'active' : 'pending',
    },
    {
      key: 'tool',
      label:
        tool === 'skipped'
          ? 'No tool needed'
          : running
            ? `Run ${running.label.replace(/[_-]/g, ' ')}`
            : 'Run a tool, if one is needed',
      state: tool,
    },
    { key: 'write', label: 'Write the answer', state: hasText ? 'active' : 'pending' },
  ];
}
