import { environment } from '../../environments/environment';

/**
 * Where the API lives.
 *
 * Read from the environment file rather than hardcoded, so a deployment can point the UI at an API
 * on another origin without a code change. See src/environments/ for what to set and why.
 *
 * Empty means "the same origin as this page", which is correct behind the dev proxy and for any
 * deployment serving the UI from the API.
 */
export const API_BASE: string = environment.apiBase;
