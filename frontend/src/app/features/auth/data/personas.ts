import { IconName } from '../../../shared/ui/icon';
import { Role } from './roles';

export interface Persona {
  readonly user: string;
  readonly tenant: string;
  readonly role: Role['value'];
  readonly can: string;
  readonly icon: IconName;
}

/** Ready-made identities for the development issuer. Any other combination can be typed in. */
export const PERSONAS: readonly Persona[] = [
  { user: 'alice', tenant: 'acme', role: 'Admin', can: 'Approves actions, manages capabilities', icon: 'verified' },
  { user: 'sam', tenant: 'acme', role: 'Analyst', can: 'Requests high-risk actions', icon: 'chart' },
  { user: 'priya', tenant: 'acme', role: 'Support', can: 'Handles incidents and documents', icon: 'document' },
  { user: 'tom', tenant: 'acme', role: 'Viewer', can: 'Reads customers and orders', icon: 'search' },
  { user: 'carl', tenant: 'contoso', role: 'Admin', can: 'A second tenant with its own data', icon: 'users' },
];
