import type { SidebarsConfig } from '@docusaurus/plugin-content-docs';

/**
 * The reading order.
 *
 * Grouped so a newcomer can go top to bottom and arrive somewhere useful. The order follows how a
 * request actually travels through the system: what the product is, its shape, the two halves that
 * serve it, then the AI that makes it interesting, then the concerns that cut across all of them.
 *
 * Emoji are load-bearing here rather than decorative: the sidebar is the one place every reader
 * sees on every page, and an icon per section makes it navigable at a glance instead of read
 * word by word.
 */
const sidebars: SidebarsConfig = {
  docs: [
    'intro',
    'getting-started',
    'architecture',
    {
      type: 'category',
      label: '🖥️ Application',
      collapsed: false,
      items: ['frontend', 'backend', 'database'],
    },
    {
      type: 'category',
      label: '✨ AI platform',
      collapsed: false,
      items: ['ai-platform', 'agents', 'capabilities', 'knowledge', 'workflows', 'approvals'],
    },
    {
      type: 'category',
      label: '🔐 Security',
      collapsed: false,
      items: ['authentication', 'authorization', 'roles-and-permissions', 'security'],
    },
    {
      type: 'category',
      label: '🧪 Testing',
      collapsed: false,
      items: ['testing', 'test-scenarios'],
    },
    {
      type: 'category',
      label: '🚀 DevOps',
      collapsed: false,
      items: ['ci-cd', 'deployment', 'troubleshooting'],
    },
    'api-reference',
  ],
};

export default sidebars;
