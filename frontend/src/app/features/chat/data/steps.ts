import { AuditEntry } from '../../../core/api.types';
import { ActivityItem } from '../../../core/chat-stream';
import { IconName } from '../../../shared/ui/icon';

export type StepTone = 'ok' | 'busy' | 'waiting' | 'bad';

export interface Step {
  readonly id: string;
  readonly title: string;
  readonly detail: string | null;
  readonly icon: IconName;
  readonly tone: StepTone;
  readonly note: string | null;
  readonly durationMs: number | null;
}

const ICONS: Record<ActivityItem['kind'], IconName> = {
  guardrail: 'guardrail',
  model: 'model',
  capability: 'capability',
  retrieval: 'retrieval',
  workflow: 'workflows',
};

const PAST: Record<string, string> = {
  get: 'Looked up',
  list: 'Listed',
  search: 'Searched',
  find: 'Searched',
  create: 'Created',
  update: 'Updated',
  cancel: 'Cancelled',
  send: 'Sent',
};

/** A finished step in words a person would use: get_order_status becomes "Looked up order status". */
function title(kind: ActivityItem['kind'], name: string, succeeded: boolean): string {
  const plain = name.replace(/[_-]/g, ' ');

  switch (kind) {
    case 'guardrail':
      return 'Checked the request';
    case 'model':
      return 'Thought it through';
    case 'retrieval':
      return 'Searched knowledge';
    case 'workflow':
      return `Ran ${plain}`;
    case 'capability': {
      const [head, ...rest] = name.split('_');
      // Past tense would claim something happened when it did not.
      return succeeded && PAST[head] ? `${PAST[head]} ${rest.join(' ')}` : plain;
    }
  }
}

const TONES: Record<string, StepTone> = {
  started: 'busy',
  succeeded: 'ok',
  skipped: 'waiting',
  denied: 'bad',
  failed: 'bad',
};

const NOTES: Record<string, string> = {
  started: 'interrupted',
  skipped: 'waiting',
  denied: 'denied',
  failed: 'failed',
};

/** The streamed events, or the audit trail when there are none. */
export function stepsFor(live: readonly ActivityItem[], audit: readonly AuditEntry[]): Step[] {
  if (live.length > 0) {
    return live.map((item) => ({
      id: item.id,
      title: title(item.kind, item.label, item.status === 'succeeded'),
      detail: item.kind === 'model' ? [item.label, item.detail].filter(Boolean).join(' · ') : item.detail,
      icon: ICONS[item.kind] ?? 'activity',
      tone: TONES[item.status] ?? 'bad',
      note: NOTES[item.status] ?? null,
      durationMs: item.durationMs,
    }));
  }

  return audit.map((entry, index) => ({
    id: `${index}-${entry.timestampUtc}`,
    title: title('capability', entry.tool ?? entry.action, entry.result === 'succeeded'),
    detail: entry.reasonCode,
    icon: 'capability' as const,
    tone: entry.result === 'succeeded' ? ('ok' as const) : ('bad' as const),
    note: entry.result === 'succeeded' ? null : entry.result,
    durationMs: null,
  }));
}

/** Whether anything was actually looked up, from either record. */
export function lookedUp(live: readonly ActivityItem[], audit: readonly AuditEntry[]): boolean {
  return (
    audit.length > 0 ||
    live.some((item) => item.kind === 'capability' || item.kind === 'retrieval' || item.kind === 'workflow')
  );
}

export interface ToolUse {
  readonly name: string;
  readonly status: string;
}

/** The capabilities and retrievals behind an answer, in call order, from either record. */
export function toolsFor(live: readonly ActivityItem[], audit: readonly AuditEntry[]): ToolUse[] {
  const streamed = live
    .filter((item) => item.kind === 'capability' || item.kind === 'retrieval')
    .map((item) => ({ name: item.label, status: item.status }));

  return streamed.length > 0
    ? streamed
    : audit.filter((entry) => entry.tool).map((entry) => ({ name: entry.tool!, status: entry.result }));
}

/** The model that answered, as the stream reported it. */
export function modelFor(live: readonly ActivityItem[]): string | null {
  return live.find((item) => item.kind === 'model')?.label ?? null;
}
