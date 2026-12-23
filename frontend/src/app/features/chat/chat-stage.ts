import { ActivityItem } from '../../core/chat-stream';
import { IconName } from '../../shared/ui/icon';

/** What the assistant is doing right now, in words a user can act on. */
export interface ChatStage {
  readonly label: string;
  readonly icon: IconName;
  /** True while the model is producing the answer, which the composer uses to soften the wait. */
  readonly writing: boolean;
}

const SENT: ChatStage = { label: 'Sending', icon: 'send', writing: false };
const CHECKING: ChatStage = { label: 'Checking the request', icon: 'guardrail', writing: false };
const THINKING: ChatStage = { label: 'Working out what to do', icon: 'agent', writing: false };
const WRITING: ChatStage = { label: 'Writing the answer', icon: 'chat', writing: true };
const RETRIEVING: ChatStage = { label: 'Searching knowledge', icon: 'retrieval', writing: false };

/**
 * Turns the activity stream into one honest sentence about what is happening.
 *
 * Every stage here is derived from an event the platform actually published, or from the arrival
 * of the first token. None of them is a timed sequence of plausible-sounding phrases - which is
 * the usual way this feature gets built, and the reason users learn to distrust it. If the
 * platform is doing something this cannot see, the answer is to publish that event rather than to
 * guess at it here.
 *
 * The order matters: the most recent unfinished thing wins, because that is what is happening
 * now. A capability call that started after the model began is the model waiting on a tool, and
 * "Looking up order status" is more useful than "Working out what to do".
 */
export function stageFor(activity: readonly ActivityItem[], hasText: boolean): ChatStage {
  // The first token settles it: whatever else is open, the answer is being written.
  if (hasText) {
    return WRITING;
  }

  if (activity.length === 0) {
    return SENT;
  }

  // Newest first: the most recently started thing that has not finished is the current one.
  const open = [...activity].reverse().find((item) => item.status === 'started');
  const current = open ?? activity[activity.length - 1];

  switch (current.kind) {
    case 'guardrail':
      return CHECKING;

    case 'retrieval':
      return RETRIEVING;

    case 'capability':
      return { label: capabilityLabel(current.label), icon: 'capability', writing: false };

    case 'workflow':
      return { label: `Running ${humanise(current.label)}`, icon: 'workflows', writing: false };

    case 'model':
    default:
      return THINKING;
  }
}

/**
 * A capability name as a phrase a person would say.
 *
 * Capabilities are named for code - get_order_status, search_incidents - and showing that raw is
 * the difference between a product and a debugger. The verb prefix carries the meaning, so it is
 * translated and the rest is simply unsnaked.
 */
function capabilityLabel(name: string): string {
  const verbs: Record<string, string> = {
    get: 'Looking up',
    list: 'Listing',
    search: 'Searching',
    find: 'Searching',
    create: 'Creating',
    update: 'Updating',
    cancel: 'Cancelling',
    send: 'Sending',
  };

  const [head, ...rest] = name.split('_');
  const verb = verbs[head];

  return verb ? `${verb} ${rest.join(' ')}` : humanise(name);
}

function humanise(name: string): string {
  return name.replace(/[_-]/g, ' ');
}
