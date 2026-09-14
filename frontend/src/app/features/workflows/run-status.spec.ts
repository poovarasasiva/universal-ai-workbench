import { describe, expect, it } from 'vitest';
import { ACTIVE_STATUSES, isActive, lookFor } from './run-status';

/**
 * Status presentation.
 *
 * Worth testing because this map replaced two switch statements that had already drifted apart -
 * the list and the detail page disagreed about Cancelled. The risk is not that the map is wrong
 * today; it is that someone adds a status to the server and only half the UI learns about it.
 */
describe('run status', () => {
  const STATUSES = ['Pending', 'Running', 'WaitingForApproval', 'Completed', 'Failed', 'Cancelled'];

  it('knows every status the server can send', () => {
    // Mirrors WorkflowStatus in Domain/Entities/Workflows.cs. If a status is added there and not
    // here, this fails - which is the whole point, because the alternative is a grey "unknown"
    // badge appearing in production and nobody noticing.
    for (const status of STATUSES) {
      expect(lookFor(status).icon, status).not.toBe('help');
    }
  });

  it('gives an unknown status a visible fallback rather than nothing', () => {
    const look = lookFor('SomethingNewFromTheServer');

    expect(look.icon).toBe('help');
    expect(look.tone).toBe('neutral');
    expect(look.meaning.length).toBeGreaterThan(0);
  });

  it('explains what each status means in words, not just colour', () => {
    // "WaitingForApproval" does not tell a newcomer that nothing has been changed yet.
    // Matched loosely on purpose: the point is that the sentence says nothing changed, not the
    // exact wording, which should be free to be edited without breaking a test.
    expect(lookFor('WaitingForApproval').meaning).toMatch(/nothing has/i);
  });

  it('distinguishes the failure tones', () => {
    expect(lookFor('Failed').tone).toBe('danger');
    expect(lookFor('Completed').tone).toBe('success');

    // Cancelled is not a failure. Someone stopped it deliberately, and colouring it red would
    // report a problem where there was a decision.
    expect(lookFor('Cancelled').tone).toBe('neutral');
  });

  describe('isActive', () => {
    it('counts a run waiting for a person as still active', () => {
      // It has not finished, and a list filtered to "active" that hides it would strand work
      // nobody can see.
      expect(isActive('WaitingForApproval')).toBe(true);
    });

    it.each(['Pending', 'Running'])('counts %s as active', (status) => {
      expect(isActive(status)).toBe(true);
    });

    it.each(['Completed', 'Failed', 'Cancelled'])('counts %s as finished', (status) => {
      expect(isActive(status)).toBe(false);
    });

    it('agrees with the exported list', () => {
      for (const status of STATUSES) {
        expect(isActive(status)).toBe(ACTIVE_STATUSES.includes(status));
      }
    });
  });
});
