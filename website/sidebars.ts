import type { SidebarsConfig } from '@docusaurus/plugin-content-docs';

/**
 * The reading order.
 *
 * Grouped so a newcomer can go top to bottom and arrive somewhere useful, rather than alphabetical
 * or one flat list of twenty entries. The order follows how a request actually travels through the
 * system: what the product is, how it is put together, then each layer it passes through, then the
 * concerns that cut across all of them.
 */
const sidebars: SidebarsConfig = {
  docs: [
    'intro',
    'getting-started',
    {
      type: 'category',
      label: 'Architecture',
      collapsed: false,
      items: ['architecture', 'frontend', 'backend', 'database'],
    },
    {
      type: 'category',
      label: 'Identity',
      collapsed: false,
      items: ['authentication', 'authorization', 'roles-and-permissions'],
    },
    {
      type: 'category',
      label: 'The agentic parts',
      collapsed: false,
      items: ['agents', 'capabilities', 'knowledge', 'workflows', 'approvals'],
    },
    {
      type: 'category',
      label: 'Engineering',
      collapsed: false,
      items: [
        'api-reference',
        'security',
        'testing',
        'test-scenarios',
        'ci-cd',
        'deployment',
        'troubleshooting',
      ],
    },
  ],
};

export default sidebars;
