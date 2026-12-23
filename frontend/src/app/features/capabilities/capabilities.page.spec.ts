import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CapabilityAccess, CapabilityPolicyRow } from '../../core/api.types';
import { Session } from '../../core/session';
import { WorkbenchApi } from '../../core/workbench.api';
import { CapabilitiesPage } from './capabilities.page';
import { answerFor, rolesAfterToggle } from './data/access';
import { toRule } from './data/rules';

function row(partial: Partial<CapabilityPolicyRow> = {}): CapabilityPolicyRow {
  return {
    name: 'get_order_status',
    description: 'Looks up an order.',
    risk: 'Read',
    requiredPermission: 'order.read',
    requiresApproval: false,
    exposeViaMcp: false,
    arguments: ['orderCode'],
    enabled: true,
    allowedRoles: [],
    rules: [],
    ruleCount: 0,
    version: 1,
    updatedBy: null,
    updatedAt: null,
    configured: false,
    ...partial,
  };
}

const cancel = row({
  name: 'cancel_order',
  risk: 'HighRiskWrite',
  requiredPermission: 'order.write',
  requiresApproval: true,
});

function accessWith(capabilities: CapabilityPolicyRow[], canEdit = true): CapabilityAccess {
  return {
    capabilities,
    canEdit,
    roles: ['Viewer', 'Analyst', 'Admin'],
    rolePermissions: {
      Viewer: ['order.read'],
      Analyst: ['order.read', 'order.write'],
      Admin: ['order.read', 'order.write', 'highrisk.execute'],
    },
  };
}

describe('access rules', () => {
  const access = accessWith([]);

  it('answers for each role the way the server would', () => {
    expect(answerFor(cancel, 'Viewer', access).verdict).toBe('missing');
    // Holding order.write is not enough for a high-risk action.
    expect(answerFor(cancel, 'Analyst', access).verdict).toBe('missing');
    expect(answerFor(cancel, 'Admin', access).verdict).toBe('approval');
    expect(answerFor(row(), 'Viewer', access).verdict).toBe('can');
    expect(answerFor(row({ enabled: false }), 'Admin', access).verdict).toBe('off');
  });

  it('never shuts Admin out, even by a list saved without it', () => {
    expect(answerFor(row({ allowedRoles: ['Viewer'] }), 'Admin', access).verdict).toBe('can');
  });

  it('removes one role and always keeps Admin', () => {
    expect(rolesAfterToggle(row(), 'Viewer', access)).toEqual(['Analyst', 'Admin']);
  });

  it('clears the list once nobody eligible is left out', () => {
    expect(rolesAfterToggle(row({ allowedRoles: ['Analyst', 'Admin'] }), 'Viewer', access)).toEqual([]);
  });

  it('names a rule with the sentence it means, and never approves on timeout', () => {
    const rule = toRule({ field: 'argument.orderCode', operator: 'Equals', value: 'ORD-1', effect: 'Deny', approvals: 1 });

    expect(rule.name).toBe('When order code is ORD-1, block it');
    expect(rule.timeoutAction).toBe('Reject');
  });
});

describe('CapabilitiesPage', () => {
  let api: {
    capabilityAccess: ReturnType<typeof vi.fn>;
    updateCapabilityPolicy: ReturnType<typeof vi.fn>;
  };

  beforeEach(() => {
    api = {
      capabilityAccess: vi.fn(() => of(accessWith([row(), cancel]))),
      updateCapabilityPolicy: vi.fn(() => of({})),
    };

    TestBed.configureTestingModule({
      providers: [
        { provide: WorkbenchApi, useValue: api },
        { provide: Session, useValue: { current: () => ({ userId: 'alice', roles: ['Admin'] }) } },
      ],
    });
  });

  const render = async () => {
    const fixture = TestBed.createComponent(CapabilitiesPage);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  };

  it('opens as the signed-in role, sorted into three lanes', async () => {
    const element = (await render()).nativeElement as HTMLElement;

    expect(element.querySelector('section.can')?.textContent).toContain('Get order status');
    expect(element.querySelector('section.approval')?.textContent).toContain('Cancel order');
  });

  it('keeps the rules when only the switch changes', async () => {
    const rule = toRule({ field: '', operator: 'Equals', value: '', effect: 'RequireApproval', approvals: 1 });
    const page = TestBed.runInInjectionContext(() => new CapabilitiesPage());

    await page['save'](row({ rules: [rule] }), { enabled: false });

    expect(api.updateCapabilityPolicy).toHaveBeenCalledWith('get_order_status', false, [], [rule]);
  });

  it('puts things back and says why when the server refuses', async () => {
    api.updateCapabilityPolicy = vi.fn(() => throwError(() => ({ error: { detail: 'Not allowed.' } })));
    const page = TestBed.runInInjectionContext(() => new CapabilitiesPage());
    await Promise.resolve();

    await page['save'](page['rows']()[0], { enabled: false });

    expect(page['rows']()[0].enabled).toBe(true);
    expect(page['saveProblem']()?.detail).toBe('Not allowed.');
  });
});
