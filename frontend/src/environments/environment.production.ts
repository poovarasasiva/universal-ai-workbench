/**
 * Production configuration, substituted for environment.ts at build time by `fileReplacements` in
 * angular.json.
 *
 * `apiBase` stays empty by default, which is right whenever the UI is served from the same origin
 * as the API — a container serving both, or a reverse proxy in front of them.
 *
 * It is NOT right for the split deployment this project is heading towards: a static frontend on
 * Netlify and the API somewhere else. For that, set the API origin here, or better, have the build
 * write it — Netlify exposes environment variables at build time, so a deploy for a different
 * backend does not need a code change:
 *
 *     apiBase: 'https://ai-workbench-api.example.com'
 *
 * Two rules if you do set it:
 *
 *   - No trailing slash. Every call in workbench.api.ts appends a path beginning with `/api`, so a
 *     trailing slash produces a double slash, which some gateways treat as a different route.
 *   - The API must allow that origin in CORS. Cross-origin is currently registered in Development
 *     only, deliberately: a deployment serving both from one origin needs no CORS at all, and
 *     enabling it by default would be a permission granted for a case that may never exist.
 */
export const environment = {
  production: true,
  apiBase: '',

  /**
   * The deployed documentation site. Set this to the Netlify address once the docs site is
   * created - see website/netlify.toml for the one field that needs setting there.
   */
  docsUrl: 'https://ai-workbench-docs.netlify.app',
} as const;
