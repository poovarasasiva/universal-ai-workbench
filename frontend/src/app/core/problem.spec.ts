import { describe, expect, it } from 'vitest';
import { isDenial, isRetryable, toProblem } from './problem';

/**
 * How a failure is described to a user.
 *
 * These tests exist because of what was actually on screen with the API stopped:
 *
 *     Request failed Http failure response for http://localhost:4200/api/approvals: 502 Bad Gateway
 *
 * That names an internal URL, quotes a status code, and tells the reader nothing they can act on.
 * Worse, the pages beside it said "Nothing awaiting a decision" and "No capabilities are
 * registered" - two statements that were false, and one of which tells an approver there is
 * nothing to approve.
 */
describe('toProblem', () => {
  it('prefers the ProblemDetails the API returned', () => {
    // The API describes its own refusals better than any generic handler can.
    const problem = toProblem({
      status: 403,
      error: {
        title: 'Not permitted',
        detail: 'You may not query the knowledge base.',
        code: 'knowledge.read_denied',
      },
    });

    expect(problem.code).toBe('knowledge.read_denied');
    expect(problem.detail).toContain('knowledge base');
  });

  describe('when the request never reached the API', () => {
    it.each([0, 502, 503, 504])('describes status %i in words a user can act on', (status) => {
      const problem = toProblem({
        status,
        message: 'Http failure response for http://localhost:4200/api/x',
      });

      expect(problem.title).toBe('Cannot reach the server');
      expect(problem.code).toBe('network.unavailable');
    });

    it('never shows the internal URL or the raw status', () => {
      const problem = toProblem({
        status: 502,
        message: 'Http failure response for http://localhost:4200/api/approvals: 502 Bad Gateway',
      });

      expect(problem.detail).not.toContain('localhost');
      expect(problem.detail).not.toContain('Bad Gateway');
      expect(problem.detail).not.toContain('Http failure');
    });

    it('says nothing was changed, which is the fact that matters', () => {
      // A request that was not received cannot have had an effect. Knowing that is the difference
      // between retrying confidently and wondering whether the action half-happened.
      expect(toProblem({ status: 0 }).detail).toMatch(/nothing was changed/i);
    });
  });

  it('falls back without inventing detail it does not have', () => {
    const problem = toProblem({ status: 500 });

    expect(problem.title).toBe('Request failed');
    expect(problem.status).toBe(500);
  });

  it('survives something that is not an error object at all', () => {
    expect(() => toProblem(undefined)).not.toThrow();
    expect(() => toProblem('a string')).not.toThrow();
  });
});

describe('isDenial', () => {
  it('recognises a 403', () => {
    expect(isDenial({ title: 'Not permitted', status: 403 })).toBe(true);
  });

  it('recognises the _denied code convention', () => {
    expect(isDenial({ title: 'x', code: 'approval.not_authorized_denied' })).toBe(true);
    expect(isDenial({ title: 'x', code: 'knowledge.read_denied' })).toBe(true);
  });

  it('does not treat a fault as a refusal', () => {
    // The distinction drives opposite reactions: a fault invites a retry, a refusal will be
    // refused again.
    expect(isDenial({ title: 'x', status: 500 })).toBe(false);
    expect(isDenial({ title: 'x', code: 'network.unavailable' })).toBe(false);
  });
});

describe('isRetryable', () => {
  it('offers a retry when the server could not be reached', () => {
    expect(isRetryable({ title: 'x', code: 'network.unavailable' })).toBe(true);
  });

  it('offers a retry when rate limited, because the budget refills', () => {
    expect(isRetryable({ title: 'x', status: 429 })).toBe(true);
  });

  it('does not offer a retry for a refusal', () => {
    // Retrying a 403 produces another 403 and teaches the user that the button does nothing.
    expect(isRetryable({ title: 'x', status: 403, code: 'knowledge.read_denied' })).toBe(false);
  });

  it('does not offer a retry for a validation error', () => {
    expect(isRetryable({ title: 'x', status: 400 })).toBe(false);
  });
});
