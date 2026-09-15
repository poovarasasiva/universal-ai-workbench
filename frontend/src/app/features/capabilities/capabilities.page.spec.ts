import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CapabilitiesPage } from './capabilities.page';
import { WorkbenchApi } from '../../core/workbench.api';
import { Session } from '../../core/session';
import { CapabilityPolicyRow } from '../../core/api.types';

/**
 * Capability administration.
 *
 * The tests below are about one claim the screen makes: **these controls can only take access
 * away**. That is a security property, and the way it fails is not a crash - it is an
 * administrator ticking "Viewer" on a high-risk capability, believing they have delegated it, and
 * being wrong. So the sentence that explains the consequence is tested as carefully as the
 * requests are.
 */
describe('CapabilitiesPage', () => {
  function row(partial: Partial<CapabilityPolicyRow> = {}): CapabilityPolicyRow {
    return {
      name: 'cancel_order',
      description: 'Cancels an order by its order code.',
      risk: 'HighRiskWrite',
      requiredPermission: 'order.write',
      requiresApproval: true,
      exposeViaMcp: false,
      enabled: true,
      allowedRoles: [],
      rules: [],
      version: 1,
      updatedBy: null,
      updatedAt: null,
      configured: false,
      ...partial,
    };
  }

  let api: {
    capabilityPolicies: ReturnType<typeof vi.fn>;
    capabilities: ReturnType<typeof vi.fn>;
    updateCapabilityPolicy: ReturnType<typeof vi.fn>;
  };

  let permissions: string[];

  beforeEach(() => {
    permissions = ['admin.manage'];

    api = {
      capabilityPolicies: vi.fn(() => of({ capabilities: [row()], roles: ['Viewer', 'Admin'] })),
      capabilities: vi.fn(() => of([])),
      updateCapabilityPolicy: vi.fn(() => of({})),
    };

    TestBed.configureTestingModule({
      providers: [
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

  /**
   * Renders and waits for the initial load.
   *
   * The await matters: the component fetches in its constructor and firstValueFrom resolves on a
   * microtask, so a synchronous detectChanges renders the empty state every time - and every
   * assertion about content would pass or fail for the wrong reason.
   */
  const render = async () => {
    const fixture = TestBed.createComponent(CapabilitiesPage);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  };

  const text = (fixture: { nativeElement: unknown }) =>
    (fixture.nativeElement as HTMLElement).textContent ?? '';

  it('states on the page that these settings can only restrict', async () => {
    // Not merely a code comment. An administrator looking at role chips will otherwise reasonably
    // assume ticking one grants something.
    expect(text(await render())).toMatch(/can only restrict/i);
  });

  it('says who may use a capability with no role restriction', async () => {
    expect(text(await render())).toMatch(/anyone holding\s+order\.write/i);
  });

  it('says a role restriction is a condition, not a grant', async () => {
    // The sentence that prevents the dangerous misunderstanding: choosing Viewer does not give
    // Viewers access, it narrows access to Viewers who ALREADY hold the permission.
    api.capabilityPolicies = vi.fn(() =>
      of({ capabilities: [row({ allowedRoles: ['Admin'] })], roles: ['Viewer', 'Admin'] }),
    );

    const rendered = text(await render());

    expect(rendered).toMatch(/only Admin/i);
    expect(rendered).toMatch(/already hold/i);
  });

  it('says plainly when a capability is off for everyone', async () => {
    api.capabilityPolicies = vi.fn(() =>
      of({ capabilities: [row({ enabled: false })], roles: ['Viewer', 'Admin'] }),
    );

    expect(text(await render())).toMatch(/turned off for everyone/i);
  });

  it('sends the change immediately rather than waiting for a save button', async () => {
    // A permission screen with unsaved state is one where someone flips a switch, walks away, and
    // believes a capability is off when it is still on.
    const fixture = await render();
    const toggle = (fixture.nativeElement as HTMLElement).querySelector('button.toggle');

    (toggle as HTMLButtonElement).click();
    await fixture.whenStable();

    expect(api.updateCapabilityPolicy).toHaveBeenCalledWith('cancel_order', false, [], []);
  });

  it('reverts the control when the server refuses the change', async () => {
    // Optimistic updates must not leave the screen claiming something the server rejected - that
    // is how a capability appears disabled while still running.
    api.updateCapabilityPolicy = vi.fn(() =>
      throwError(() => ({ error: { title: 'Refused', detail: 'Not allowed.' } })),
    );

    const fixture = await render();
    const toggle = (fixture.nativeElement as HTMLElement).querySelector(
      'button.toggle',
    ) as HTMLButtonElement;

    expect(toggle.classList.contains('on')).toBe(true);

    toggle.click();
    await fixture.whenStable();
    fixture.detectChanges();

    const after = (fixture.nativeElement as HTMLElement).querySelector('button.toggle');

    expect(after?.classList.contains('on')).toBe(true);
    expect(text(fixture)).toContain('Refused');
  });

  it('shows the read-only view to a caller without admin.manage', async () => {
    permissions = [];

    const fixture = await render();

    expect(api.capabilityPolicies).not.toHaveBeenCalled();
    expect(api.capabilities).toHaveBeenCalled();
    expect(text(fixture)).toMatch(/needs the.*admin\.manage/is);
  });

  it('does not render any control that could change policy in the read-only view', async () => {
    // The server enforces this; the UI must not imply otherwise by showing dead switches.
    permissions = [];

    const element = (await render()).nativeElement as HTMLElement;

    expect(element.querySelectorAll('button.toggle')).toHaveLength(0);
    expect(element.querySelectorAll('button.role')).toHaveLength(0);
  });

  describe('conditional rules', () => {
    it('sends the existing rules when only the switch is toggled', async () => {
      // The endpoint treats an absent rule list as "no rules". A screen that omitted them while
      // toggling availability would silently delete a tenant's policy - and the administrator
      // would have no reason to suspect it, because they only touched a switch.
      const existing = {
        name: 'large refunds need two managers',
        conditions: [{ field: 'argument.amount', operator: 'GreaterThan' as const, value: '5000' }],
        effect: 'Escalate' as const,
        approverRole: 'Admin',
        approvalsRequired: 2,
        timeoutAction: 'Reject' as const,
      };

      api.capabilityPolicies = vi.fn(() =>
        of({ capabilities: [row({ rules: [existing] })], roles: ['Viewer', 'Admin'] }),
      );

      const page = TestBed.runInInjectionContext(() => new CapabilitiesPage());
      await Promise.resolve();

      page['setEnabled'](page['rows']()[0], false);
      await Promise.resolve();

      expect(api.updateCapabilityPolicy).toHaveBeenCalledWith('cancel_order', false, [], [
        existing,
      ]);
    });

    it('adds a rule without a condition when no field is given', async () => {
      // "Always needs approval here" is a legitimate rule. Inventing an empty condition instead
      // would produce a rule testing a field nothing supplies, which never matches - so the rule
      // would sit in the list doing nothing while looking like a restriction.
      const page = TestBed.runInInjectionContext(() => new CapabilitiesPage());
      await Promise.resolve();

      page['startAdding'](page['rows']()[0]);
      page['draft'].update((draft) => ({ ...draft, name: 'always ask' }));
      page['addRule'](page['rows']()[0]);
      await Promise.resolve();

      const sent = api.updateCapabilityPolicy.mock.calls[0][3];
      expect(sent).toHaveLength(1);
      expect(sent[0].conditions).toEqual([]);
      expect(sent[0].name).toBe('always ask');
    });

    it('offers only roles that can actually approve', async () => {
      // The server refuses a rule naming a role that cannot decide approvals, because such a rule
      // strands the run. Offering the full list would let someone pick Viewer and be refused for a
      // reason the screen never hinted at.
      const page = TestBed.runInInjectionContext(() => new CapabilitiesPage());
      await Promise.resolve();

      expect(page['approverRoles']()).toEqual(['Admin']);
    });

    it('describes a rule as intent rather than as a data structure', () => {
      const page = TestBed.runInInjectionContext(() => new CapabilitiesPage());

      const described = page['describe']({
        name: 'big refunds',
        conditions: [{ field: 'argument.amount', operator: 'GreaterThan', value: '5000' }],
        effect: 'Escalate',
        approverRole: 'Admin',
        approvalsRequired: 2,
        timeoutAction: 'Reject',
      });

      expect(described).toContain('argument.amount is over 5000');
      expect(described).toContain('2 people must approve');
      expect(described).toContain('reject');
    });

    it('never offers a timeout action that approves', () => {
      // A timeout is the absence of a decision. An "approve on timeout" option would turn an
      // unattended queue into a rubber stamp, so it must not be offerable from the screen either.
      const page = TestBed.runInInjectionContext(() => new CapabilitiesPage());

      expect(page['timeoutActions'].some((action) => /approve/i.test(action))).toBe(false);
    });
  });
});
