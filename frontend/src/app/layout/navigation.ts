import { IconName } from '../shared/ui/icon';

/** One destination in the left navigation. */
export interface NavItem {
  readonly path: string;
  readonly label: string;
  readonly icon: IconName;
}

export interface NavSection {
  readonly label: string;
  readonly items: readonly NavItem[];
}

/** The navigation as data: adding a screen is an edit here, not in the shell template. */
export const NAVIGATION: readonly NavSection[] = [
  {
    label: 'Workspace',
    items: [
      { path: '/chat', label: 'Chat', icon: 'chat' },
      { path: '/knowledge', label: 'Knowledge', icon: 'knowledge' },
      { path: '/workflows', label: 'Workflows', icon: 'workflows' },
    ],
  },
  {
    label: 'Administration',
    items: [
      { path: '/approvals', label: 'Approvals', icon: 'approvals' },
      { path: '/capabilities', label: 'Capabilities', icon: 'capabilities' },
      { path: '/usage', label: 'Usage', icon: 'chart' },
    ],
  },
];
