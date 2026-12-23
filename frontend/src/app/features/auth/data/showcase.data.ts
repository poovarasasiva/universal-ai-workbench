import { IconName } from '../../../shared/ui/icon';

export interface Point {
  readonly icon: IconName;
  readonly title: string;
  readonly detail: string;
}

/** How one request travels through the platform. */
export const FLOW: readonly Point[] = [
  { icon: 'chat', title: 'You ask', detail: 'plain English' },
  { icon: 'agent', title: 'AI decides', detail: 'which tool' },
  { icon: 'guardrail', title: 'App authorizes', detail: 'allowed or not' },
  { icon: 'capability', title: 'Code executes', detail: 'deterministic' },
  { icon: 'verified', title: 'Audited', detail: 'every call' },
];

export const MODULES: readonly Point[] = [
  { icon: 'chat', title: 'Chat', detail: 'Ask about orders, customers and incidents, and see which tool answered.' },
  { icon: 'knowledge', title: 'Knowledge', detail: 'Answers from your documents, with the passage and version.' },
  { icon: 'workflows', title: 'Workflows', detail: 'Agents run multi-step jobs in the background.' },
  { icon: 'approvals', title: 'Approvals', detail: 'Destructive actions wait for a person to say yes.' },
  { icon: 'capabilities', title: 'Capabilities', detail: 'Decide what the assistant may do, role by role.' },
  { icon: 'chart', title: 'Usage', detail: 'Tokens, spend and activity against your limits.' },
];

export const GUARANTEES: readonly string[] = [
  'The model never touches the database or credentials',
  'Each tenant sees only its own data',
  'Runs locally: Ollama, PostgreSQL, Qdrant, Redis',
  'Connects to other tools over MCP',
];
