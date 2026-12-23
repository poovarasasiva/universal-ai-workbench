import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApprovalsPage } from './approvals.page';
import { WorkbenchApi } from '../../core/workbench.api';
import { Session } from '../../core/session';
import { PendingApproval } from '../../core/api.types';

/**
 * The approval queue.
 *
 * Two audiences with genuinely different needs, which is why this screen is two layouts rather
 * than one with a button hidden. A non-approver previously got a title, a subtitle and one grey
 * line in an otherwise empty page - it read as a page that had failed to load rather than a
 * boundary that had been enforced.
 *
 * The tests about binding and the unverified rationale matter most: they are the two claims an
 * approver relies on to trust what they are being shown.
 */
describe('ApprovalsPage', () => {
  function approval(partial: Partial<PendingApproval> = {}): PendingApproval {
    return {
      approvalId: 'a-1',
      workflowExecutionId: 'w-1',
      capabilityName: 'cancel_order',
      risk: 'HighRiskWrite',
      arguments: '{"orderCode":"ORD-1005","reason":"the customer changed their mind"}',
      rationale: 'the customer changed their mind',
      expectedEffect: 'Cancels an order by its order code.',
      requestedBy: 'alice',
      requestedAt: '2026-09-14T13:02:00Z',
      expiresAt: '2026-09-15T13:02:00Z',
      approvalsRequired: 1,
      approvalsRecorded: 0,
      approverRole: null,
      editedBy: null,
      ...partial,
    };
  }

  let permissions: string[];
  let api: {
    approvals: ReturnType<typeof vi.fn>;
    approve: ReturnType<typeof vi.fn>;
    reject: ReturnType<typeof vi.fn>;
  };

  beforeEach(() => {
    permissions = ['highrisk.execute'];

    api = {
      approvals: vi.fn(() => of({ approvals: [approval()] })),
      approve: vi.fn(() => of({})),
      reject: vi.fn(() => of({})),
    };

    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: WorkbenchApi, useValue: api },
        {
          provide: Session,
          useValue: {
            has: (permission: string) => permissions.includes(permission),
            current: () => ({ userId: 'alice', tenantId: 'acme', roles: ['Admin'] }),
          },
        },
      ],
    });
  });

  const render = async () => {
    const fixture = TestBed.createComponent(ApprovalsPage);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  };

  const text = (fixture: { nativeElement: unknown }) =>
    ((fixture.nativeElement as HTMLElement).textContent ?? '').replace(/\s+/g, ' ');

  describe('someone who may decide', () => {
    it('asks a plain question and says what each answer does', async () => {
      const rendered = text(await render());

      expect(rendered).toContain('Cancel order ORD-1005?');
      expect(rendered).toMatch(/if you approve/i);
      expect(rendered).toMatch(/if you reject/i);
      expect(rendered).toContain('No, keep the order');
    });

    it('shows the exact arguments that will run, not a summary', async () => {
      // The design rule of the screen. An approver must never have to trust a description of
      // what is about to happen.
      const rendered = text(await render());

      expect(rendered).toContain('ORD-1005');
      expect(rendered).toContain('Exactly what will run');
    });

    it('says the approval is bound to those arguments', async () => {
      // Without this, approving looks like approving a capability in general rather than one
      // specific order.
      const rendered = text(await render());

      expect(rendered).toMatch(/bound/i);
      expect(rendered).toMatch(/cannot authorise a different order/i);
    });

    it('labels the model rationale as an unverified claim', async () => {
      // The platform does not vouch for it, and an approver reading it as fact is the whole risk.
      expect(text(await render())).toMatch(/unverified claim/i);
    });

    it('names who asked and when', async () => {
      const rendered = text(await render());

      expect(rendered).toContain('alice');
      expect(rendered).toMatch(/requested by/i);
    });

    it('shows the risk level as a severity, not just a word', async () => {
      const element = (await render()).nativeElement as HTMLElement;

      expect(element.querySelector('app-risk-indicator')).not.toBeNull();
      expect(element.textContent).toContain('High risk');
    });

    it('says the decision note goes into the audit trail', async () => {
      expect(text(await render())).toMatch(/audit trail/i);
    });

    it('approves with the note that was typed', async () => {
      const fixture = await render();
      const input = (fixture.nativeElement as HTMLElement).querySelector(
        'input',
      ) as HTMLInputElement;

      input.value = 'Confirmed by phone';
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();

      const approve = [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')].find(
        (b) => b.textContent?.includes('Yes, cancel the order'),
      ) as HTMLButtonElement;

      approve.click();
      await fixture.whenStable();

      expect(api.approve).toHaveBeenCalledWith('w-1', 'Confirmed by phone');
    });

    it('removes a decided item rather than showing it again', async () => {
      const fixture = await render();

      const approve = [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')].find(
        (b) => b.textContent?.includes('Yes, cancel the order'),
      ) as HTMLButtonElement;

      approve.click();
      await fixture.whenStable();
      fixture.detectChanges();

      expect(text(fixture)).toMatch(/nothing awaiting a decision/i);
    });

    it('explains an empty queue rather than leaving a blank page', async () => {
      api.approvals = vi.fn(() => of({ approvals: [] }));

      const rendered = text(await render());

      expect(rendered).toMatch(/nothing awaiting a decision/i);
      expect(rendered).toMatch(/pause here before they run/i);
    });
  });

  describe('someone who may not decide', () => {
    beforeEach(() => {
      permissions = [];
    });

    it('never asks the server for a queue it may not have', async () => {
      // The endpoint refuses without highrisk.execute. Requesting anyway would turn a boundary
      // into an error message.
      await render();

      expect(api.approvals).not.toHaveBeenCalled();
    });

    it('explains the rule and who holds the permission', async () => {
      const rendered = text(await render());

      expect(rendered).toContain('highrisk.execute');
      expect(rendered).toMatch(/only Admin holds/i);
    });

    it('says why the rule exists, not just that it does', async () => {
      // The reasoning is the point: someone who could not perform an action must not be able to
      // authorise it, or the gate becomes a way around the permission.
      expect(text(await render())).toMatch(
        /could not perform an action should not be able to permit/i,
      );
    });

    it('shows what the process is, so the feature does not look broken', async () => {
      const rendered = text(await render());

      expect(rendered).toMatch(/run pauses before anything is changed/i);
      expect(rendered).toMatch(/audit trail/i);
    });

    it('offers the thing they can actually do', async () => {
      const element = (await render()).nativeElement as HTMLElement;
      const link = element.querySelector('a.go');

      expect(link?.getAttribute('href')).toBe('/workflows');
      expect(link?.textContent).toMatch(/runs/i);
    });

    it('shows no decision controls at all', async () => {
      const element = (await render()).nativeElement as HTMLElement;
      const buttons = [...element.querySelectorAll('button')].map((b) => b.textContent ?? '');

      expect(buttons.some((label) => /approve|reject|yes,|no,/i.test(label))).toBe(false);
      expect(element.querySelector('app-approval-card')).toBeNull();
    });
  });

  describe('correcting the arguments', () => {
    it('sends an edit without approving anything', async () => {
      // The property worth protecting. An approver who could edit and approve in one action could
      // raise an amount past the rule that gated it and authorise it in the same click, so the
      // screen must send the correction and stop.
      const page = TestBed.runInInjectionContext(() => new ApprovalsPage());
      await Promise.resolve();

      const pending = page['approvals']()[0];
      page['startEditing'](pending);
      page['draft'].set('{"orderCode":"ORD-9999"}');

      await page['saveEdit'](pending);

      expect(api.approve).toHaveBeenCalledWith('w-1', '', '{"orderCode":"ORD-9999"}');

      // One call: the edit. Not an edit followed by an approval.
      expect(api.approve).toHaveBeenCalledTimes(1);
    });

    it('starts the correction from what is actually there', async () => {
      // An empty box would have somebody retyping an order code from memory, which is how the
      // wrong order gets cancelled by the person who was supposed to prevent that.
      const page = TestBed.runInInjectionContext(() => new ApprovalsPage());
      await Promise.resolve();

      page['startEditing'](page['approvals']()[0]);

      expect(page['draft']()).toContain('ORD-1005');
    });

    it('says that a quorum is still outstanding rather than implying the action ran', async () => {
      api.approvals = vi.fn(() =>
        of({
          approvals: [approval({ approvalsRequired: 2, approvalsRecorded: 1, approverRole: 'Admin' })],
        }),
      );

      const fixture = await render();
      const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

      expect(text).toContain('2 separate approvals');
      expect(text).toContain('1 so far');
      expect(text).toMatch(/will not run until the last one/i);
    });

    it('says who corrected the arguments, when somebody did', async () => {
      // Otherwise the next approver reads the model's proposal and a colleague's correction as the
      // same thing, and cannot tell which they are agreeing to.
      api.approvals = vi.fn(() => of({ approvals: [approval({ editedBy: 'manager-one' })] }));

      const fixture = await render();
      const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

      expect(text).toContain('manager-one');
      expect(text).toMatch(/corrected them/i);
    });
  });
});
