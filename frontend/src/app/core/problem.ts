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

  return {
    title: 'Request failed',
    status: response?.status,
    detail: response?.message ?? 'The request could not be completed.',
  };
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
