import { IconName } from '../../shared/ui/icon';

export interface PermissionInfo {
  readonly name: string;
  readonly meaning: string;
}

export interface PermissionGroup {
  readonly id: string;
  readonly label: string;
  readonly icon: IconName;
  readonly permissions: Readonly<Record<string, PermissionInfo>>;
}

/** Plain-language meaning of every permission the API issues (see Domain/Permissions). */
export const PERMISSION_GROUPS: readonly PermissionGroup[] = [
  {
    id: 'knowledge',
    label: 'Knowledge',
    icon: 'knowledge',
    permissions: {
      'knowledge.read': { name: 'Ask documents', meaning: 'Ask questions answered from indexed documents' },
      'document.read': { name: 'List documents', meaning: 'See the list of indexed documents' },
      'document.write': { name: 'Upload documents', meaning: 'Upload and index documents' },
    },
  },
  {
    id: 'data',
    label: 'Data',
    icon: 'retrieval',
    permissions: {
      'order.read': { name: 'View orders', meaning: 'Look up orders' },
      'order.write': { name: 'Change orders', meaning: 'Change orders' },
      'customer.read': { name: 'View customers', meaning: 'Look up customers' },
      'customer.write': { name: 'Change customers', meaning: 'Change customers' },
      'incident.read': { name: 'Search incidents', meaning: 'Search incidents' },
      'incident.write': { name: 'Edit incidents', meaning: 'Create and update incidents' },
    },
  },
  {
    id: 'agents',
    label: 'Agents',
    icon: 'agent',
    permissions: {
      'workflow.execute': { name: 'Start agent runs', meaning: 'Start background agent runs' },
      'research.execute': { name: 'Web research', meaning: 'Run web research' },
      'code.execute': { name: 'Run code tools', meaning: 'Run code tools' },
      'memory.write': { name: 'Save memories', meaning: 'Let the assistant remember facts' },
    },
  },
  {
    id: 'governance',
    label: 'Governance',
    icon: 'verified',
    permissions: {
      'highrisk.execute': { name: 'Approve high risk', meaning: 'Approve and perform high-risk actions' },
      'admin.manage': { name: 'Administer', meaning: 'Manage capability policies and read the audit trail' },
    },
  },
];
