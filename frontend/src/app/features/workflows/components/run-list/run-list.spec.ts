import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { beforeEach, describe, expect, it } from 'vitest';
import { WorkflowRunSummary } from '../../../../core/api.types';
import { RunListComponent } from './run-list';

/**
 * The run list.
 *
 * The duration tests are the important ones, and they exist because of a real bug: a run closed by
 * reconciliation showed "317m 58s", because its completedAt records when the abandonment was
 * noticed rather than when the work stopped. The column reported five hours of work that never
 * happened, in the same place and format as a genuinely slow run.
 */
describe('RunListComponent', () => {
  function run(partial: Partial<WorkflowRunSummary> = {}): WorkflowRunSummary {
    return {
      id: 'run-1',
      workflow: 'order-status',
      status: 'Completed',
      stopReason: 'None',
      requestedBy: 'alice',
      createdAt: '2026-09-13T10:00:00Z',
      startedAt: '2026-09-13T10:00:00Z',
      completedAt: '2026-09-13T10:00:45Z',
      abandoned: false,
      stepCount: 1,
      toolCallCount: 0,
      input: 'What is the status of ORD-1001?',
      error: null,
      ...partial,
    };
  }

  @Component({
    imports: [RunListComponent],
    template: `<app-run-list [runs]="runs()" [loading]="loading()" [filtered]="filtered()" />`,
  })
  class Host {
    readonly runs = signal<readonly WorkflowRunSummary[]>([]);
    readonly loading = signal(false);
    readonly filtered = signal(false);
  }

  let fixture: ReturnType<typeof TestBed.createComponent<Host>>;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    fixture = TestBed.createComponent(Host);
  });

  const render = () => {
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  };

  const cells = (element: HTMLElement) =>
    Array.from(element.querySelectorAll('tbody tr td')).map((cell) => cell.textContent?.trim());

  it('reports a real duration for a run that genuinely ran', () => {
    fixture.componentInstance.runs.set([run()]);

    expect(cells(render())).toContain('45s');
  });

  it('renders minutes and seconds for a long run', () => {
    fixture.componentInstance.runs.set([run({ completedAt: '2026-09-13T10:03:05Z' })]);

    expect(cells(render())).toContain('3m 5s');
  });

  it('reports no duration at all for an abandoned run', () => {
    // The bug. completedAt here is when reconciliation noticed the orphan - hours after the
    // process died - so subtracting gives a number that describes nothing.
    fixture.componentInstance.runs.set([
      run({
        status: 'Failed',
        abandoned: true,
        startedAt: '2026-09-13T10:00:00Z',
        completedAt: '2026-09-13T15:20:00Z',
        error: 'The run did not finish and its process is no longer active.',
      }),
    ]);

    const element = render();
    const text = element.textContent ?? '';

    expect(text).toContain('—');
    expect(text).not.toContain('320m');
    expect(text).not.toMatch(/\d+m \d+s/);
  });

  it('explains the dash rather than leaving it mysterious', () => {
    fixture.componentInstance.runs.set([run({ abandoned: true })]);

    const unknown = render().querySelector('.unknown');

    expect(unknown?.getAttribute('title')).toMatch(/not known/i);
  });

  it('distinguishes an abandoned run from a slow one in the same list', () => {
    // Side by side is the case that matters: the two must not look alike.
    fixture.componentInstance.runs.set([
      run({ id: 'a', abandoned: true, completedAt: '2026-09-13T15:20:00Z' }),
      run({ id: 'b', completedAt: '2026-09-13T10:03:05Z' }),
    ]);

    const rows = render().querySelectorAll('tbody tr');

    expect(rows[0].textContent).toContain('—');
    expect(rows[1].textContent).toContain('3m 5s');
  });

  it('shows an error beneath the request it belongs to', () => {
    fixture.componentInstance.runs.set([
      run({ status: 'Failed', error: 'Order has already shipped.' }),
    ]);

    expect(render().querySelector('.request .error')?.textContent).toContain('already shipped');
  });

  describe('empty states', () => {
    it('says nothing has been run yet, and that a run survives the browser', () => {
      const text = render().textContent ?? '';

      expect(text).toContain('No runs yet');
      expect(text).toMatch(/close the browser/i);
    });

    it('says the filter is the reason when a filter is active', () => {
      // Distinguishing "you have nothing" from "your filter hides everything" is the difference
      // between a dead end and an obvious next click.
      fixture.componentInstance.filtered.set(true);

      expect(render().textContent).toContain('No runs with that status');
    });

    it('shows a skeleton while loading rather than claiming emptiness', () => {
      fixture.componentInstance.loading.set(true);

      const element = render();

      expect(element.querySelectorAll('.skeleton').length).toBeGreaterThan(0);
      expect(element.textContent).not.toContain('No runs yet');
    });
  });

  it('is reachable by keyboard', () => {
    // Rows are clickable, so they must also be focusable and activatable - otherwise the list is
    // navigable with a mouse only.
    fixture.componentInstance.runs.set([run()]);

    const row = render().querySelector('tbody tr');

    expect(row?.getAttribute('tabindex')).toBe('0');
    expect(row?.getAttribute('role')).toBe('link');
  });
});
