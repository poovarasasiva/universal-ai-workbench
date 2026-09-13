import { BadgeTone } from '../../core/ui/badge';
import { IconName } from '../../core/ui/icon';

/** How one run status should look wherever it appears. */
export interface RunStatusLook {
  readonly tone: BadgeTone;
  readonly icon: IconName;
  /** Plain-language meaning, used as a tooltip. The status word alone assumes knowledge. */
  readonly meaning: string;
}

const LOOKS: Record<string, RunStatusLook> = {
  Pending: { tone: 'neutral', icon: 'pending', meaning: 'Queued, not started yet.' },
  Running: { tone: 'running', icon: 'running', meaning: 'In progress right now.' },
  WaitingForApproval: {
    tone: 'warning',
    icon: 'approvals',
    meaning: 'Paused. Nothing has changed - a person must decide before it continues.',
  },
  Completed: { tone: 'success', icon: 'succeeded', meaning: 'Finished successfully.' },
  Failed: { tone: 'danger', icon: 'failed', meaning: 'Stopped before finishing.' },
  Cancelled: { tone: 'neutral', icon: 'denied', meaning: 'Stopped deliberately.' },
};

const UNKNOWN: RunStatusLook = {
  tone: 'neutral',
  icon: 'help',
  meaning: 'Unrecognised status.',
};

/**
 * One place deciding how a run status looks.
 *
 * It was previously a switch in the list and a different switch in the detail page, which had
 * already disagreed - Cancelled was grey in one and absent from the other. Status colour is
 * learned before the word is read, so it has to be identical everywhere or it teaches the wrong
 * thing.
 */
export function lookFor(status: string): RunStatusLook {
  return LOOKS[status] ?? UNKNOWN;
}

/** Statuses that mean a run is still going, so a list knows when to keep polling. */
export const ACTIVE_STATUSES: readonly string[] = ['Pending', 'Running', 'WaitingForApproval'];

export function isActive(status: string): boolean {
  return ACTIVE_STATUSES.includes(status);
}
