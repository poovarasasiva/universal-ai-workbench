import { IconName } from '../core/ui/icon';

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

/**
 * The navigation, as data.
 *
 * Separated from the shell component so adding a section is a data edit rather than a template
 * edit - the difference between a new feature touching one obvious file and a new feature
 * touching the layout everyone else is also working in.
 */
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
