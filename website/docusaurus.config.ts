import type { Config } from '@docusaurus/types';
import type * as Preset from '@docusaurus/preset-classic';

/**
 * Documentation site for AI Workbench.
 *
 * Built with Docusaurus and deployed to GitHub Pages. The blog is off: this is a reference for
 * people working on the system, and a blog would be a second thing to keep current that nobody
 * would.
 */
const config: Config = {
  title: 'AI Workbench',
  tagline: 'How an agentic AI platform is built, and why it is built that way',
  favicon: 'img/favicon.svg',

  url: 'https://poovarasasiva.github.io',
  baseUrl: '/universal-ai-workbench/',
  organizationName: 'poovarasasiva',
  projectName: 'universal-ai-workbench',
  deploymentBranch: 'gh-pages',
  trailingSlash: false,

  // Broken links fail the build. Documentation that links to a page somebody renamed is worse
  // than documentation that is missing, because a reader trusts it until it wastes their time.
  onBrokenLinks: 'throw',

  markdown: {
    hooks: {
      onBrokenMarkdownLinks: 'warn',
    },
  },

  i18n: {
    defaultLocale: 'en',
    locales: ['en'],
  },

  presets: [
    [
      'classic',
      {
        docs: {
          sidebarPath: './sidebars.ts',
          routeBasePath: '/',
          editUrl:
            'https://github.com/poovarasasiva/universal-ai-workbench/tree/master/website/',
        },
        blog: false,
        theme: {
          customCss: './src/css/custom.css',
        },
      } satisfies Preset.Options,
    ],
  ],

  themeConfig: {
    image: 'img/social-card.png',

    colorMode: {
      // The application has a proper dark theme, so its documentation should too.
      defaultMode: 'light',
      respectPrefersColorScheme: true,
    },

    navbar: {
      title: 'AI Workbench',
      logo: {
        alt: 'AI Workbench',
        src: 'img/logo.svg',
      },
      items: [
        { type: 'docSidebar', sidebarId: 'docs', position: 'left', label: 'Documentation' },
        {
          href: 'https://github.com/poovarasasiva/universal-ai-workbench',
          label: 'GitHub',
          position: 'right',
        },
      ],
    },

    footer: {
      style: 'dark',
      links: [
        {
          title: 'Start here',
          items: [
            { label: 'What it is', to: '/' },
            { label: 'Running it locally', to: '/getting-started' },
            { label: 'Architecture', to: '/architecture' },
          ],
        },
        {
          title: 'The hard parts',
          items: [
            { label: 'Authorization', to: '/authorization' },
            { label: 'Agents and tools', to: '/agents' },
            { label: 'Security', to: '/security' },
          ],
        },
        {
          title: 'More',
          items: [
            {
              label: 'GitHub',
              href: 'https://github.com/poovarasasiva/universal-ai-workbench',
            },
          ],
        },
      ],
      copyright: `AI Workbench. Documentation built with Docusaurus.`,
    },

    prism: {
      additionalLanguages: ['csharp', 'bash', 'json', 'yaml', 'sql'],
    },

    tableOfContents: {
      minHeadingLevel: 2,
      maxHeadingLevel: 3,
    },
  } satisfies Preset.ThemeConfig,
};

export default config;
