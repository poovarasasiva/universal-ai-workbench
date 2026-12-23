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

  /*
   * Served from two places, which is why the url and baseUrl are read from the environment rather
   * than written here: Netlify at the root of its own domain, and GitHub Pages at
   * /universal-ai-workbench/. A hard-coded '/' breaks the Pages copy as a page that loads with no
   * CSS - which reads as a broken build rather than a wrong setting.
   *
   * Netlify serves the site at the root of its own domain - hence the default baseUrl '/'
   * rather than the '/repository-name/' a GitHub Pages project site needs.
   *
   * Netlify sets URL to the site's primary address during a build, so nothing has to be hardcoded
   * or updated when the site is renamed. The fallback is only used for a local `npm run build`,
   * where the value affects nothing but generated absolute links.
   *
   * Both are overridable, so publishing to GitHub Pages later needs no code change:
   *   DOCS_URL=https://poovarasasiva.github.io DOCS_BASE_URL=/universal-ai-workbench/ npm run build
   */
  url: process.env.DOCS_URL ?? process.env.URL ?? 'https://ai-workbench-docs.netlify.app',
  baseUrl: process.env.DOCS_BASE_URL ?? '/',

  organizationName: 'poovarasasiva',
  projectName: 'universal-ai-workbench',
  trailingSlash: false,

  // Broken links fail the build. Documentation that links to a page somebody renamed is worse
  // than documentation that is missing, because a reader trusts it until it wastes their time.
  onBrokenLinks: 'throw',

  markdown: {
    mermaid: true,
    hooks: {
      onBrokenMarkdownLinks: 'warn',
    },
  },

  // Diagrams are written as text in the page that uses them, so a diagram cannot drift from its
  // prose the way an exported image does - and updating one is an edit, not a round trip through
  // a drawing tool.
  themes: ['@docusaurus/theme-mermaid'],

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
        { href: 'pathname:///configuration-guide.html', label: 'Configure & run', position: 'left' },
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

    mermaid: {
      theme: { light: 'neutral', dark: 'dark' },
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
