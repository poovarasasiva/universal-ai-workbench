/**
 * Development configuration.
 *
 * `apiBase` is empty because the dev server proxies `/api` to the API on port 5080, so the browser
 * talks to its own origin and there is no CORS involved. See proxy.conf.json.
 */
export const environment = {
  production: false,

  /**
   * Where the API lives, as an origin with no trailing slash. Empty means "the same origin as this
   * page", which is correct both behind the dev proxy and for a deployment that serves the UI from
   * the API.
   */
  apiBase: '',
} as const;

export type Environment = typeof environment;
