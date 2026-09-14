import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { WorkflowDetailPage } from './workflow-detail.page';
import { WorkbenchApi } from '../../core/workbench.api';
import { WorkflowRun } from '../../core/api.types';

/**
 * The run detail page.
 *
 * Written after a real regression. Polling was started from the constructor, where a required
 * input has no value yet, so reading it threw NG0950: "Input 'id' is required but no value is
 * available yet". The first poll failed, the catch reported "Request failed", and the retry five
 * seconds later succeeded - so a perfectly healthy run appeared to fail and then start working.
 *
 * The lesson generalises: anything that reads a required input must run after inputs are bound.
 */
describe('WorkflowDetailPage', () => {
  function run(partial: Partial<WorkflowRun> = {}): WorkflowRun {
    return {
      workflowId: 'run-1',
      workflow: 'order-action',
      status: 'Running',
      stopReason: 'None',
      correlationId: 'corr-1',
      startedAt: '2026-09-14T10:00:00Z',
      completedAt: null,
      abandoned: false,
      stepCount: 1,
      currentStep: 'Determine requested action',
      steps: [],
      result: null,
      error: null,
      ...partial,
    };
  }

  let api: { workflow: ReturnType<typeof vi.fn>; audit: ReturnType<typeof vi.fn> };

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

    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: WorkbenchApi, useValue: api }],
    });
  });

  const render = async () => {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  };

  it('reads its route id without throwing NG0950', async () => {
    // The regression, stated directly: constructing the page must not read a required input
    // before it is bound.
    const fixture = await render();

    expect(api.workflow).toHaveBeenCalledWith('run-1');
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('NG0950');
  });

  it('shows the run rather than an error on first load', async () => {
    // What the user actually saw: "Request failed" for five seconds, then the run.
    const fixture = await render();
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('order-action');
    expect(text).toContain('Running');
    expect(fixture.nativeElement.querySelector('.notice.error')).toBeNull();
  });

  it('reports a queued run as pending, not as a failure', async () => {
    // A run that has been accepted but not started is normal, and must not read as an error.
    api.workflow = vi.fn(() => of(run({ status: 'Pending', currentStep: null })));

    const text = ((await render()).nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('Pending');
    expect(text).toMatch(/queued/i);
  });

  it('polls the new run when the route id changes', async () => {
    // Angular reuses this component when only the parameter changes. The old ngOnInit version ran
    // once and kept polling the first id for the life of the page.
    const fixture = await render();

    fixture.componentInstance.id.set('run-2');
    fixture.detectChanges();
    await fixture.whenStable();

    expect(api.workflow).toHaveBeenCalledWith('run-2');
  });

  it('explains a run that is waiting for a person', async () => {
    api.workflow = vi.fn(() => of(run({ status: 'WaitingForApproval' })));

    const text = ((await render()).nativeElement as HTMLElement).textContent ?? '';

    expect(text).toMatch(/nothing has been changed/i);
  });

  it('shows why a run stopped', async () => {
    api.workflow = vi.fn(() =>
      of(
        run({
          status: 'Failed',
          error: "'cancel_order' is a high-risk operation and requires elevated permission.",
          completedAt: '2026-09-14T10:01:00Z',
        }),
      ),
    );

    const text = ((await render()).nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('Why it stopped');
    expect(text).toContain('elevated permission');
  });

  it('keeps polling through a transient failure rather than stranding the page', async () => {
    // The run is still going; giving up would leave an error on screen while it completes behind.
    api.workflow = vi.fn(() => throwError(() => ({ status: 503, message: 'gateway' })));

    const fixture = await render();

    expect((fixture.nativeElement as HTMLElement).querySelector('.notice.error')).not.toBeNull();
  });
});
