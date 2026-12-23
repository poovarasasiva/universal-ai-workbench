import { IconName } from '../../../shared/ui/icon';

export interface Role {
  readonly value: 'Viewer' | 'User' | 'Support' | 'Analyst' | 'Admin';
  readonly summary: string;
  readonly icon: IconName;
}

/** The roles the development issuer will mint, with what each one is actually for. */
export const ROLES: readonly Role[] = [
  { value: 'Viewer', summary: 'Read customers and orders', icon: 'search' },
  { value: 'User', summary: 'Run workflows, read knowledge', icon: 'user' },
  { value: 'Support', summary: 'Adds incidents and documents', icon: 'document' },
  { value: 'Analyst', summary: 'May request a high-risk action', icon: 'chart' },
  { value: 'Admin', summary: 'May approve one, and administer capabilities', icon: 'verified' },
];
