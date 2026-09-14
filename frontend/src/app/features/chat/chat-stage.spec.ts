import { describe, expect, it } from 'vitest';
import { ActivityItem } from '../../core/chat-stream';
import { stageFor } from './chat-stage';

/**
 * Progress stages.
 *
 * The property that matters is not that the labels are pretty. It is that every stage is caused by
 * something the platform actually reported - because the tempting way to build this feature is a
 * timer walking through plausible phrases, and a progress display that invents its own content is
 * worse than one that says nothing.
 */
function item(
  partial: Partial<ActivityItem> & Pick<ActivityItem, 'kind' | 'status'>,
): ActivityItem {
  return {
    id: partial.id ?? Math.random().toString(36),
    label: partial.label ?? 'thing',
    detail: partial.detail ?? null,
    durationMs: partial.durationMs ?? null,
    at: partial.at ?? new Date().toISOString(),
    ...partial,
  };
}

describe('stageFor', () => {
  it('says it is sending before anything has been reported', () => {
    expect(stageFor([], false).label).toBe('Sending');
  });

  it('reports the guardrail check, which happens before any model is called', () => {
    const stage = stageFor([item({ kind: 'guardrail', status: 'started' })], false);

    expect(stage.label).toBe('Checking the request');
    expect(stage.writing).toBe(false);
  });

  it('switches to writing the moment real text arrives', () => {
    // The first token is the only honest signal for this, and it beats every other stage: whatever
    // is still open, the answer is visibly being produced.
    const stage = stageFor([item({ kind: 'model', status: 'started' })], true);

    expect(stage.label).toBe('Writing the answer');
    expect(stage.writing).toBe(true);
  });

  it('prefers the most recently started step over an older one still open', () => {
    // A capability that starts while the model is open means the model is waiting on a tool.
    // "Looking up order status" is the useful thing to say; "Working out what to do" is stale.
    const stage = stageFor(
      [
        item({ kind: 'model', status: 'started' }),
        item({ kind: 'capability', status: 'started', label: 'get_order_status' }),
      ],
      false,
    );

    expect(stage.label).toBe('Looking up order status');
  });

  it('falls back to the last event when nothing is open', () => {
    const stage = stageFor(
      [
        item({ kind: 'guardrail', status: 'succeeded' }),
        item({ kind: 'model', status: 'succeeded' }),
      ],
      false,
    );

    expect(stage.label).toBe('Working out what to do');
  });

  describe('capability names read as phrases, not identifiers', () => {
    it.each([
      ['get_order_status', 'Looking up order status'],
      ['search_incidents', 'Searching incidents'],
      ['cancel_order', 'Cancelling order'],
      ['list_documents', 'Listing documents'],
      ['update_customer_record', 'Updating customer record'],
    ])('renders %s as "%s"', (name, expected) => {
      const stage = stageFor([item({ kind: 'capability', status: 'started', label: name })], false);

      expect(stage.label).toBe(expected);
    });

    it('unsnakes a name whose verb it does not know rather than showing raw code', () => {
      // The failure mode to avoid is "fetch_page" appearing verbatim in a progress line. Unknown
      // verb, still a phrase.
      const stage = stageFor(
        [item({ kind: 'capability', status: 'started', label: 'fetch_page' })],
        false,
      );

      expect(stage.label).toBe('fetch page');
      expect(stage.label).not.toContain('_');
    });
  });

  it('never returns an empty label', () => {
    // An empty stage renders as a blank strip with a spinner, which reads as broken.
    const kinds: ActivityItem['kind'][] = [
      'model',
      'capability',
      'retrieval',
      'guardrail',
      'workflow',
    ];

    for (const kind of kinds) {
      const stage = stageFor([item({ kind, status: 'started', label: 'x' })], false);

      expect(stage.label.length, kind).toBeGreaterThan(0);
      expect(stage.icon, kind).toBeTruthy();
    }
  });
});
