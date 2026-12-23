import { PendingApproval } from '../../../core/api.types';

/** An approval phrased as the question the approver is actually being asked. */
export interface Wording {
  readonly question: string;
  readonly ifYes: string;
  readonly ifNo: string;
  readonly yes: string;
  readonly no: string;
}

type Args = Readonly<Record<string, unknown>>;

const BY_CAPABILITY: Readonly<Record<string, (args: Args, item: PendingApproval) => Wording>> = {
  cancel_order: (args) => {
    const code = typeof args['orderCode'] === 'string' ? args['orderCode'] : null;

    return {
      question: code ? `Cancel order ${code}?` : 'Cancel this order?',
      ifYes: `${code ? `Order ${code}` : 'The order'} is cancelled and will not be fulfilled.`,
      ifNo: 'The order is left as it is, and the run stops.',
      yes: 'Yes, cancel the order',
      no: 'No, keep the order',
    };
  },
};

/** Any capability without its own entry: say what it is and what the server says it does. */
function generic(_: Args, item: PendingApproval): Wording {
  return {
    question: `Allow “${item.capabilityName.replace(/[_.]/g, ' ')}”?`,
    ifYes: item.expectedEffect || 'The action runs with the values under Technical details.',
    ifNo: 'Nothing is changed, and the run stops.',
    yes: 'Yes, allow it',
    no: 'No, block it',
  };
}

export function wordingFor(item: PendingApproval): Wording {
  let args: Args = {};

  try {
    args = (JSON.parse(item.arguments) ?? {}) as Args;
  } catch {
    // Unreadable arguments still get the generic question; the raw text stays visible below it.
  }

  return (BY_CAPABILITY[item.capabilityName] ?? generic)(args, item);
}
