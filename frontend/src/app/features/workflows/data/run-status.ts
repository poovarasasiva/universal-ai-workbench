import { BadgeTone } from '../../../shared/ui/badge';
import { IconName } from '../../../shared/ui/icon';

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

/** Statuses that mean a run has not finished. Used for filtering, not for deciding poll rate. */
export const ACTIVE_STATUSES: readonly string[] = ['Pending', 'Running', 'WaitingForApproval'];

export function isActive(status: string): boolean {
  return ACTIVE_STATUSES.includes(status);
}

/**
 * Whether a run will change on its own.
 *
 * The distinction that decides how often to ask. Pending and Running move by themselves, so a few
 * seconds is the right cadence. WaitingForApproval does not: it changes only when a person decides,
 * and an approval may legitimately sit for its full 24-hour expiry. Polling that every four seconds
 * is twenty thousand requests to watch something no machine is going to change.
 *
 * It is still polled, just slowly - the decision can be made in another tab, or by somebody else.
 */
export function isProgressing(status: string): boolean {
  return status === 'Pending' || status === 'Running';
}

/**
 * What a stop reason means, in the words a reader needs.
 *
 * Only consulted when a run stopped short. "Stopped deliberately" was accurate for a cancellation
 * and actively unhelpful for a rejection: it described the shape of the event and hid the part
 * that matters, which is that somebody reviewed the action and said no.
 */
const STOP_REASONS: Record<string, string> = {
  Requester: 'Cancelled by the person who started it.',
  Approver: 'Rejected by a reviewer. Nothing was changed.',
  Timeout: 'Stopped after exceeding its time limit.',
  Abandoned: 'Interrupted by a restart, and closed out later.',
  Fault: 'Stopped because something went wrong.',
};

/** A short label for a stop reason, for a badge beside the status. */
const STOP_LABELS: Record<string, string> = {
  Requester: 'cancelled by requester',
  Approver: 'rejected by reviewer',
  Timeout: 'timed out',
  Abandoned: 'abandoned',
  Fault: 'failed',
};

export function stopReasonMeaning(reason: string | null | undefined): string | null {
  return reason ? (STOP_REASONS[reason] ?? null) : null;
}

export function stopReasonLabel(reason: string | null | undefined): string | null {
  return reason ? (STOP_LABELS[reason] ?? null) : null;
}

/** The status as a person would write it. The server sends one PascalCase word. */
export function statusLabel(status: string): string {
  return status === 'WaitingForApproval' ? 'Needs approval' : status;
}
