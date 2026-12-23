import { WorkflowStep } from '../../../core/api.types';

interface ExpectedStep {
  readonly actor: string;
  readonly name: string;
}

/**
 * The steps each workflow records, in order, with the actor and name the backend uses
 * (UniversalAIWorkbench.AI/Workflows). Goal plans add their own steps after planning.
 */
const EXPECTED: Readonly<Record<string, readonly ExpectedStep[]>> = {
  'general-assistant': [{ actor: 'Assistant', name: 'Answer question' }],
  'knowledge-rag': [{ actor: 'ResearchAgent', name: 'Retrieve and answer' }],
  'order-status': [{ actor: 'DataAgent', name: 'Look up order data' }],
  'incident-investigation': [
    { actor: 'DataAgent', name: 'Gather operational data' },
    { actor: 'AnalysisAgent', name: 'Determine likely cause' },
    { actor: 'ValidationAgent', name: 'Verify grounding' },
  ],
  'order-action': [
    { actor: 'Orchestrator', name: 'Determine requested action' },
    { actor: 'CapabilityInvoker', name: 'Cancel order' },
  ],
  'deep-research': [
    { actor: 'ResearchPlanner', name: 'Plan searches' },
    { actor: 'ResearchAgent', name: 'Search for sources' },
    { actor: 'ResearchAgent', name: 'Fetch sources' },
    { actor: 'ResearchSynthesiser', name: 'Write the answer' },
  ],
  goal: [{ actor: 'Planner', name: 'Plan the work' }],
  agent: [{ actor: 'Agent', name: 'Answer' }],
};

export type StepState = 'done' | 'failed' | 'active' | 'pending';

export interface TimelineStep {
  readonly key: string;
  readonly actor: string;
  readonly name: string;
  readonly state: StepState;
  readonly summary: string | null;
  readonly durationMs: number;
}

/**
 * The recorded steps, followed by the ones still to come. A finished run shows only what was
 * recorded; a run that is live or paused also lists what has not started yet.
 */
export function timelineFor(
  workflow: string,
  steps: readonly WorkflowStep[],
  live: boolean,
  open: boolean,
): TimelineStep[] {
  const recorded: TimelineStep[] = steps.map((step) => {
    const status = step.status.toLowerCase();

    return {
      key: `step-${step.sequence}`,
      actor: step.actor,
      name: step.name,
      state:
        status === 'completed'
          ? 'done'
          : status === 'failed'
            ? 'failed'
            : live
              ? 'active'
              : 'pending',
      summary: step.summary,
      durationMs: step.durationMs,
    };
  });

  if (!open) {
    return recorded;
  }

  const expected = EXPECTED[workflow] ?? [];
  const names = new Set(steps.map((step) => step.name));
  const reached = expected.reduce((last, step, index) => (names.has(step.name) ? index : last), -1);

  const ahead: TimelineStep[] = expected
    .slice(reached + 1)
    .filter((step) => !names.has(step.name))
    .map((step) => ({ ...step, key: step.name, state: 'pending', summary: null, durationMs: 0 }));

  // Between two recorded steps the next one is the thing being worked on.
  if (live && !recorded.some((step) => step.state === 'active') && ahead.length > 0) {
    ahead[0] = { ...ahead[0], state: 'active' };
  }

  return [...recorded, ...ahead];
}
