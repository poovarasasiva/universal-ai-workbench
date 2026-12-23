import { IconName } from '../../../shared/ui/icon';

export interface Suggestion {
  readonly title: string;
  readonly prompt: string;
  readonly icon: IconName;
}

/** Welcome-screen starters, matched to the seeded demo data. */
export const SUGGESTIONS: readonly Suggestion[] = [
  { title: 'Track an order', prompt: 'What is the status of order ORD-1001?', icon: 'lookup' },
  { title: 'Meet a customer', prompt: 'Tell me about customer CUST-1001.', icon: 'user' },
  { title: 'Find customers', prompt: 'Which customers have Logistics in their name?', icon: 'users' },
  { title: 'Review incidents', prompt: 'What are the most recent critical incidents?', icon: 'risk' },
];
