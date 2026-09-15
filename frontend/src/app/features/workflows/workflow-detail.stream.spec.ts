import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { WorkflowDetailPage } from './workflow-detail.page';
import { WorkbenchApi } from '../../core/workbench.api';
import { RunStream, RunEvent } from '../../core/run-stream';
import { WorkflowRun } from '../../core/api.types';

/**
 * The run detail page, driven by the run journal rather than by a timer.
 *
 * The behaviour worth pinning is not "it subscribes". It is that the page updates when something
 * actually happens, and that it keeps working when the stream cannot be opened at all - because a
 * proxy that buffers, an old browser, or a network that forbids long connections are all ordinary,
 * and a page that only works with a live stream is worse than one that polls.
 */
describe('WorkflowDetailPage streaming', () => {
  function run(partial: Partial<WorkflowRun> = {}): WorkflowRun {
    return {
      workflowId: 'run-1',
      workflow: 'goal',
      status: 'Running',
      stopReason: 'None',
      correlationId: 'corr-1',
      startedAt: '2026-09-14T10:00:00Z',
      completedAt: null,
      abandoned: false,
      stepCount: 1,
      currentStep: 'Plan the work',
      steps: [],
      result: null,
      error: null,
      ...partial,
    };
  }

  function event(sequence: number, type: string): RunEvent {
    return { sequence, type, name: 'a step', metadata: null, traceCorrelationId: null, at: '' };
  }

  let api: { workflow: ReturnType<typeof vi.fn>; audit: ReturnType<typeof vi.fn> };
  let stream: { watch: ReturnType<typeof vi.fn> };

  @Component({
    imports: [WorkflowDetailPage],
    template: `<app-workflow-detail [id]="id()" />`,
  })
  class Host {
    readonly id = signal('run-1');
  }

  beforeEach(() => {
    api = {
      workflow: vi.fn(() => of(run())),
      audit: vi.fn(() => of({ entries: [] })),
    };

    stream = { watch: vi.fn(async () => undefined) };

    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: WorkbenchApi, useValue: api },
        { provide: RunStream, useValue: stream },
      ],
    });
  });

  it('refreshes the run when a journal event arrives', async () => {
    // The point of the stream: a step finishes and the page updates within a request, rather than
    // whenever the poll interval next comes round.
    let opened = 0;

    stream.watch.mockImplementation(
      async (_id: string, _after: number, onEvent: (event: RunEvent) => void) => {
        opened += 1;

        // Only the first connection delivers, so the component settles instead of reconnecting
        // for the life of the test.
        if (opened === 1) {
          onEvent(event(1, 'StepCompleted'));
          onEvent(event(2, 'StepStarted'));
        }
      },
    );

    TestBed.createComponent(Host).detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));

    // One poll on load, plus one per event. Without the stream this page would have made exactly
    // one call in the same span of time.
    expect(api.workflow.mock.calls.length).toBeGreaterThanOrEqual(3);
  });

  it('reconnects from the last sequence it saw rather than replaying', async () => {
    // A dropped connection must not re-deliver everything that already happened. The page keeps
    // the cursor because fetch-based streaming means the browser is not keeping it for us.
    const cursors: number[] = [];

    stream.watch.mockImplementation(
      async (_id: string, after: number, onEvent: (event: RunEvent) => void) => {
        cursors.push(after);

        // Deliver once, then nothing - so the component reconnects exactly once and then stops,
        // rather than looping for the life of the test.
        if (cursors.length === 1) {
          onEvent(event(7, 'StepCompleted'));
        }
      },
    );

    TestBed.createComponent(Host).detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 1200));

    // Opened at 0, reopened from the last sequence it actually saw.
    expect(cursors[0]).toBe(0);
    expect(cursors[1]).toBe(7);
  });

  it('keeps working when the stream never opens', async () => {
    // The fallback that matters. watch() resolves without delivering anything - which is what a
    // refused connection or a buffering proxy looks like - and the page must still show the run.
    stream.watch.mockImplementation(async () => undefined);

    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();

    expect(api.workflow).toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('goal');
  });

  it('does not reconnect to a run that has finished', async () => {
    // The server closes the stream on a terminal event. Reconnecting to a completed run would be
    // an endless loop of opening a connection that immediately ends.
    api.workflow = vi.fn(() => of(run({ status: 'Completed', completedAt: '2026-09-14T10:05:00Z' })));

    stream.watch.mockImplementation(
      async (_id: string, _after: number, onEvent: (event: RunEvent) => void) => {
        onEvent(event(1, 'RunCompleted'));
      },
    );

    TestBed.createComponent(Host).detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 20));

    expect(stream.watch.mock.calls.length).toBe(1);
  });
});
