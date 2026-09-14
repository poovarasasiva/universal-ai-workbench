import { ProblemDetails } from './api.types';

/**
 * Turns whatever the HTTP client threw into the ProblemDetails the API actually returned.
 *
 * This lives in its own module because it is used by every screen that can fail, which is all of
 * them. It previously sat in conversation.ts, so a page with nothing to do with chat imported the
 * chat conversation module - and its whole dependency graph - purely to describe an error. That is
 * a dependency created by where a function happened to be written rather than by what it does.
 */
export function toProblem(error: unknown): ProblemDetails {
  const response = error as { error?: ProblemDetails; status?: number; message?: string };

  // The API returns ProblemDetails as the body of a failed response, so the useful thing is
  // usually already inside HttpErrorResponse.error.
  if (response?.error && typeof response.error === 'object') {
    return response.error;
  }

  // A transport failure has no ProblemDetails, because nothing on the far side ever answered.
  // Angular's message for these is "Http failure response for http://localhost:4200/api/x: 502
  // Bad Gateway", which names an internal URL, quotes a status code, and tells the reader nothing
  // they can act on. Observed verbatim on screen with the API stopped.
  if (isTransportFailure(response?.status)) {
    return {
      title: 'Cannot reach the server',
      status: response?.status,
      code: 'network.unavailable',
      detail:
        'The request did not reach the API, so nothing was changed. It may be restarting, or the ' +
        'connection may have dropped. Try again in a moment.',
    };
  }

  return {
    title: 'Request failed',
    status: response?.status,
    detail: response?.message ?? 'The request could not be completed.',
  };
}

/**
 * Whether the request never reached an application at all.
 *
 * 0 is the browser refusing or the connection failing; 502, 503 and 504 are a proxy or gateway
 * answering because the service behind it did not. In every case the important fact for a user is
 * the same, and it is the one worth saying: **nothing happened**. A request that was not received
 * cannot have had an effect, so retrying is safe.
 */
function isTransportFailure(status: number | undefined): boolean {
  return status === 0 || status === 502 || status === 503 || status === 504;
}

/** Whether retrying stands a chance. A refusal will be refused again; a dropped connection may not. */
export function isRetryable(problem: ProblemDetails): boolean {
  return problem.code === 'network.unavailable' || problem.status === 429;
}

/**
 * Whether a failure is a refusal rather than a fault.
 *
 * Worth a shared function because the two call for opposite reactions, and the distinction was
 * being re-derived per screen. A fault invites a retry; a refusal will be refused again, and the
 * useful next step is a different role - so presenting them identically teaches people that the
 * system is unreliable when it is in fact working exactly as designed.
 */
export function isDenial(problem: ProblemDetails): boolean {
  return problem.status === 403 || (problem.code ?? '').endsWith('_denied');
}
