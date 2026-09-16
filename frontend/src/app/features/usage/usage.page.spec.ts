import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { UsagePage } from './usage.page';
import { WorkbenchApi } from '../../core/workbench.api';
import { UsageToday } from '../../core/api.types';

/**
 * The usage screen.
 *
 * Two distinctions carry these tests, because collapsing either is how a dashboard starts lying:
 * **no limit is not a limit of zero**, and **nothing spent is not nothing priced**. Both render as
 * "0" if nobody is careful, and both then tell somebody the opposite of the truth.
 */
describe('UsagePage', () => {
  function usage(partial: Partial<UsageToday> = {}): UsageToday {
    return {
      currency: 'USD',
      tokens: { used: 1200, limit: 10_000, remaining: 8_800 },
      spend: { tenant: 1.5, user: 0.5, tenantLimit: 5, userLimit: 2 },
      priced: true,
      ...partial,
    };
  }

  let api: { usageToday: ReturnType<typeof vi.fn> };

  beforeEach(() => {
    api = { usageToday: vi.fn(() => of(usage())) };

    TestBed.configureTestingModule({
      providers: [{ provide: WorkbenchApi, useValue: api }],
    });
  });

  async function render() {
    const fixture = TestBed.createComponent(UsagePage);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('shows what has been used against what is allowed', async () => {
    const fixture = await render();
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('1,200');
    expect(text).toContain('10,000');
  });

  it('says there is no limit rather than drawing an empty bar', async () => {
    // A budget of "unlimited" rendered as 0% reads as "you have nothing left", which is the exact
    // opposite of what it means.
    api.usageToday = vi.fn(() =>
      of(usage({ tokens: { used: 500, limit: null, remaining: null } })),
    );

    const fixture = await render();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('no limit set');
    expect(element.querySelectorAll('.bar')).toHaveLength(2); // the two spend meters only
  });

  it('explains a zero that means nothing is priced', async () => {
    // The laptop case, and the one most likely to be misread as a broken meter. A local
    // deployment spends nothing because no model costs anything, not because nothing ran.
    api.usageToday = vi.fn(() =>
      of(usage({ priced: false, spend: { tenant: 0, user: 0, tenantLimit: null, userLimit: null } })),
    );

    const fixture = await render();
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

    expect(text).toMatch(/not because nothing has run/i);
  });

  it('does not overflow the bar when an allowance is already spent', async () => {
    // Being over is reported by the number. A bar wider than its container is just a broken
    // layout on the screen somebody opens when they are already in trouble.
    api.usageToday = vi.fn(() =>
      of(usage({ spend: { tenant: 12, user: 0.5, tenantLimit: 5, userLimit: 2 } })),
    );

    const fixture = await render();

    expect(fixture.componentInstance['tenantShare']()).toBe(1);
  });

  it('reports a failure instead of showing stale or invented numbers', async () => {
    api.usageToday = vi.fn(() =>
      throwError(() => ({ status: 503, error: { title: 'Unavailable', detail: 'try later' } })),
    );

    const fixture = await render();
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('Unavailable');
    expect(text).not.toContain('1,200');
  });
});
