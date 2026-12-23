import { AuditEntry } from '../../../core/api.types';

export type Range = '24h' | '14d';
export type Outcome = 'succeeded' | 'waiting' | 'failed';

export interface Bucket {
  readonly label: string;
  readonly total: number;
  readonly succeeded: number;
  readonly waiting: number;
  readonly failed: number;
}

export interface CapabilityStat {
  readonly tool: string;
  readonly calls: number;
  /** Share of calls that succeeded, 0 to 1. */
  readonly successRate: number;
  readonly denied: number;
  readonly lastUsed: string;
}

export const OUTCOMES: readonly { key: Outcome; label: string }[] = [
  { key: 'succeeded', label: 'Succeeded' },
  { key: 'waiting', label: 'Needs approval' },
  { key: 'failed', label: 'Denied or failed' },
];

const HOUR = 3_600_000;
const DAY = 24 * HOUR;

export const outcomeOf = (result: string): Outcome =>
  result === 'succeeded' ? 'succeeded' : result === 'approval_required' ? 'waiting' : 'failed';

/** Entries counted into equal slots ending now. Entries outside the window are left out. */
export function bucketise(entries: readonly AuditEntry[], range: Range, now: number): Bucket[] {
  const size = range === '24h' ? HOUR : DAY;
  const slots = range === '24h' ? 24 : 14;
  const end = Math.floor(now / size) * size + size;
  const counts = Array.from({ length: slots }, () => ({ succeeded: 0, waiting: 0, failed: 0 }));

  for (const entry of entries) {
    const index = slots - 1 - Math.floor((end - 1 - Date.parse(entry.timestampUtc)) / size);

    if (index >= 0 && index < slots) {
      counts[index][outcomeOf(entry.result)]++;
    }
  }

  return counts.map((count, index) => {
    const at = new Date(end - (slots - index) * size);
    const label =
      range === '24h'
        ? at.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })
        : at.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' });

    return { label, total: count.succeeded + count.waiting + count.failed, ...count };
  });
}

/** One row per capability, most used first. Entries with no tool are not capability calls. */
export function capabilityStats(entries: readonly AuditEntry[]): CapabilityStat[] {
  const rows = new Map<string, { calls: number; ok: number; denied: number; lastUsed: string }>();

  for (const entry of entries) {
    if (!entry.tool) {
      continue;
    }

    const row = rows.get(entry.tool) ?? { calls: 0, ok: 0, denied: 0, lastUsed: entry.timestampUtc };
    row.calls++;
    row.ok += entry.result === 'succeeded' ? 1 : 0;
    row.denied += entry.result === 'denied' ? 1 : 0;

    if (Date.parse(entry.timestampUtc) > Date.parse(row.lastUsed)) {
      row.lastUsed = entry.timestampUtc;
    }

    rows.set(entry.tool, row);
  }

  return [...rows]
    .map(([tool, row]) => ({
      tool,
      calls: row.calls,
      successRate: row.ok / row.calls,
      denied: row.denied,
      lastUsed: row.lastUsed,
    }))
    .sort((a, b) => b.calls - a.calls);
}

export function ago(timestamp: string, now: number): string {
  const minutes = Math.max(0, Math.floor((now - Date.parse(timestamp)) / 60_000));

  if (minutes < 1) return 'just now';
  if (minutes < 60) return `${minutes}m ago`;
  if (minutes < 1440) return `${Math.floor(minutes / 60)}h ago`;
  return `${Math.floor(minutes / 1440)}d ago`;
}

/** Y-axis ticks from zero to a round number at or above the peak, in steps of 1, 2 or 5. */
export function niceTicks(peak: number, count = 4): number[] {
  const rough = Math.max(1, peak) / count;
  const magnitude = 10 ** Math.floor(Math.log10(rough));
  const step = Math.max(1, ([1, 2, 5].find((n) => n * magnitude >= rough) ?? 10) * magnitude);
  const steps = Math.max(1, Math.ceil(peak / step));
  return Array.from({ length: steps + 1 }, (_, i) => i * step);
}
