import { IconName } from '../../../shared/ui/icon';

/** Plain-language description of one agent, keyed by the workflow name the API registers. */
export interface AgentProfile {
  readonly title: string;
  readonly icon: IconName;
  /** A few words for the list, short enough to fit on one line. */
  readonly summary: string;
  readonly solves: string;
  readonly how: readonly string[];
  readonly placeholder: string;
  /** Goals this agent can actually do. Seeded demo records only. */
  readonly examples: readonly string[];
  /** An illustration of what goes in and what comes back. Always labelled "Example" on screen. */
  readonly example: { readonly input: string; readonly output: string };
  /** Set when this deployment cannot run the agent; the card is disabled and shows it. */
  readonly unavailable?: string;
}

/**
 * Whether a web search provider is configured. The definitions endpoint does not report it, and
 * the shipped setting is Research:Provider "none", so the default here is off.
 */
const RESEARCH_ENABLED = false;

/** The "let the platform route it" choice. Its value is the empty workflow name. */
export const AUTOMATIC: AgentProfile = {
  title: 'Choose for me',
  icon: 'brand',
  summary: 'Routes your request',
  solves: 'Not sure which agent fits? The platform reads your request and routes it.',
  how: [
    'Your request is classified',
    'The matching agent takes over',
    'Actions that change data are never picked automatically',
  ],
  example: {
    input: 'What is the status of ORD-1001?',
    output: 'Routed to Order status, which replies with the order’s state and delivery date.',
  },
  placeholder: 'Describe what you need in a sentence or two',
  examples: [
    'What is the status of ORD-1001?',
    'Why did customer Acme Industrial have authentication failures yesterday?',
    'What is our certificate rotation policy?',
  ],
};

const PROFILES: Readonly<Record<string, AgentProfile>> = {
  'incident-investigation': {
    title: 'Incident investigation',
    icon: 'search',
    summary: 'Why a customer sees failures',
    solves: 'Finds out why a customer is seeing failures.',
    how: [
      'Works out which customer and time window you mean',
      'Searches incidents and related orders',
      'Writes findings backed by what it actually found',
    ],
    example: {
      input: 'Why did Acme Industrial get sign-in errors yesterday?',
      output: 'Likely cause, the incidents that support it, and a confidence level.',
    },
    placeholder: 'Who is affected, what is failing, and when?',
    examples: [
      'Why did customer Acme Industrial have authentication failures yesterday?',
      'Which customers had repeated failures?',
    ],
  },
  'order-status': {
    title: 'Order status',
    icon: 'lookup',
    summary: 'Where an order or shipment is',
    solves: 'Answers where an order or shipment is, and who the customer is.',
    how: ['Reads your question', 'Looks up orders or customers', 'Answers from those records only'],
    example: {
      input: 'Where is order ORD-1001?',
      output: 'Delivered. Carrier, tracking number and dates, from the order record.',
    },
    placeholder: 'Which order or customer do you want to know about?',
    examples: [
      'What is the status of ORD-1001?',
      'Tell me about customer CUST-1002',
      'Which orders have not been delivered yet?',
    ],
  },
  'order-action': {
    title: 'Change an order',
    icon: 'risk',
    summary: 'Cancel an order, with approval',
    solves: 'Cancels an order, but only after a person approves it.',
    how: [
      'Extracts the order code and your reason',
      'Checks the order’s current state',
      'Pauses until an approver agrees, then cancels',
    ],
    example: {
      input: 'Cancel ORD-1005, the customer changed their mind.',
      output: 'Waiting for approval. After a yes: “Order ORD-1005 cancelled.”',
    },
    placeholder: 'Which order should be cancelled, and why?',
    examples: ['Please cancel order ORD-1005, the customer changed their mind.'],
  },
  'knowledge-rag': {
    title: 'Knowledge answer',
    icon: 'knowledge',
    summary: 'Answers from your documents',
    solves: 'Answers from your indexed policies and documents, with citations.',
    how: ['Searches your documents', 'Gives the best passages to the model', 'Cites its sources'],
    example: {
      input: 'How long are client certificates valid?',
      output: 'A short answer with the document and passage it came from.',
    },
    placeholder: 'What do you want to know from your documents?',
    examples: [
      'What is our certificate rotation policy?',
      'What does the runbook say about failed deployments?',
    ],
  },
  'general-assistant': {
    title: 'General assistant',
    icon: 'chat',
    summary: 'A question, no tools',
    solves: 'Answers a general question, with no tools and no document search.',
    how: ['Sends your question to the model', 'Returns the answer as written'],
    example: {
      input: 'Draft a polite note about a delayed shipment.',
      output: 'The drafted note. No records are looked up.',
    },
    placeholder: 'Ask a general question',
    examples: ['What can you help me with?'],
  },
  'deep-research': {
    title: 'Deep research',
    icon: 'research',
    summary: 'Cited answers from the web',
    solves: 'Researches an open question across public web sources, citing every claim.',
    how: ['Plans several searches', 'Reads the sources', 'Writes a cited synthesis'],
    example: {
      input: 'What are current MCP security practices?',
      output: 'A summary with a cited source for each claim.',
    },
    placeholder: 'What should be researched?',
    examples: [
      'Research current MCP security practices',
      'What is the industry view on agent sandboxing?',
    ],
    unavailable: RESEARCH_ENABLED
      ? undefined
      : 'Web search is not configured here. Set Research:Provider to enable it.',
  },
  goal: {
    title: 'Goal planner',
    icon: 'layers',
    summary: 'Plans a bigger goal in steps',
    solves: 'Breaks a bigger goal into steps and revises the plan when a step fails.',
    how: ['Writes a plan', 'Hands each step to an agent', 'Re-plans if a step fails'],
    example: {
      input: 'Review Acme Industrial: orders, incidents, risks.',
      output: 'A plan, then the findings of each step put together.',
    },
    placeholder: 'What outcome do you want?',
    examples: ['Review Acme Industrial: recent orders, open incidents and anything at risk.'],
  },
  agent: {
    title: 'Data agent',
    icon: 'agent',
    summary: 'Works over your business data',
    solves: 'Runs a configured agent over your business data.',
    how: [
      'Plain text goes to the data agent',
      'It calls only the tools you are permitted to use',
      'It can ask you a question if something is unclear',
    ],
    example: {
      input: 'List Fabrikam Logistics’ recent orders and flag problems.',
      output: 'The orders, with anything late or odd called out.',
    },
    placeholder: 'What should the agent find out?',
    examples: ['List recent orders for Fabrikam Logistics and flag any problems.'],
  },
};

/** The profile for a workflow. Unknown ones (a new module) fall back to the server's description. */
export function profileFor(name: string, description = ''): AgentProfile {
  return (
    PROFILES[name] ?? {
      title: name.replace(/[-_]/g, ' ').replace(/^./, (c) => c.toUpperCase()),
      icon: 'workflows',
      summary: description || 'Registered by this deployment',
      example: { input: 'A goal in plain language', output: 'The result of the run' },
      solves: description || 'A workflow registered by this deployment.',
      how: ['Reads your goal', 'Works through its steps', 'Reports the result'],
      placeholder: 'Describe the goal',
      examples: [],
    }
  );
}
