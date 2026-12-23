import { CapabilityAccess, CapabilityPolicyRow } from '../../../core/api.types';
import { PERMISSION_GROUPS } from '../../../layout/profile-menu/permission-catalog';
import { IconName } from '../../../shared/ui/icon';

/** What happens when somebody with a given role asks for a capability. */
export type Verdict = 'can' | 'approval' | 'blocked' | 'missing' | 'off';

export interface Answer {
  readonly verdict: Verdict;
  /** The sentence shown beside the verdict. */
  readonly reason: string;
}

const HIGH_RISK = ['HighRiskWrite', 'Critical'];

/**
 * The same checks the server makes, in the same order: switched off, permission, high-risk
 * permission, the tenant's role list, then approval. The server remains the one that enforces it.
 */
export function answerFor(
  row: CapabilityPolicyRow,
  role: string,
  access: Pick<CapabilityAccess, 'rolePermissions'>,
): Answer {
  if (!row.enabled) {
    return { verdict: 'off', reason: 'Turned off for everyone' };
  }

  const held = access.rolePermissions[role] ?? [];

  if (!held.includes(row.requiredPermission)) {
    return { verdict: 'missing', reason: `${role} does not have “${permissionName(row.requiredPermission)}”` };
  }

  if (HIGH_RISK.includes(row.risk) && !held.includes('highrisk.execute')) {
    return { verdict: 'missing', reason: `High risk: ${role} cannot perform it` };
  }

  if (row.allowedRoles.length > 0 && role !== 'Admin' && !row.allowedRoles.includes(role)) {
    return { verdict: 'blocked', reason: `An admin removed ${role} here` };
  }

  return row.requiresApproval
    ? { verdict: 'approval', reason: 'A person approves it first' }
    : { verdict: 'can', reason: row.ruleCount > 0 ? 'Allowed, unless a rule applies' : 'Runs straight away' };
}

/** Whether an administrator can switch this role on or off: only if it could use it at all. */
export function isAdjustable(answer: Answer, role: string): boolean {
  return role !== 'Admin' && (answer.verdict === 'can' || answer.verdict === 'approval' || answer.verdict === 'blocked');
}

/**
 * The role list to save after switching one role. An empty list means "everyone with the
 * permission", so it is used whenever nobody eligible is left out. Admin is always kept.
 */
export function rolesAfterToggle(
  row: CapabilityPolicyRow,
  role: string,
  access: Pick<CapabilityAccess, 'roles' | 'rolePermissions'>,
): string[] {
  const eligible = access.roles.filter(
    (candidate) => answerFor({ ...row, enabled: true, allowedRoles: [] }, candidate, access).verdict !== 'missing',
  );
  const current = eligible.filter((r) => row.allowedRoles.length === 0 || row.allowedRoles.includes(r));
  const next = current.includes(role) ? current.filter((r) => r !== role) : [...current, role];

  if (eligible.every((r) => next.includes(r))) {
    return [];
  }

  return next.includes('Admin') ? next : [...next, 'Admin'];
}

/** cancel_order → Cancel order. */
export function titleOf(name: string): string {
  const words = name.replaceAll('_', ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

export function permissionName(permission: string): string {
  for (const group of PERMISSION_GROUPS) {
    const info = group.permissions[permission];
    if (info) {
      return info.name;
    }
  }

  return permission;
}

export interface Domain {
  readonly label: string;
  readonly icon: IconName;
}

const DOMAINS: Record<string, Domain> = {
  order: { label: 'Orders', icon: 'lookup' },
  customer: { label: 'Customers', icon: 'users' },
  incident: { label: 'Incidents', icon: 'warning' },
  document: { label: 'Knowledge', icon: 'knowledge' },
  knowledge: { label: 'Knowledge', icon: 'knowledge' },
  research: { label: 'Research', icon: 'research' },
};

export function domainOf(row: CapabilityPolicyRow): Domain {
  return DOMAINS[row.requiredPermission.split('.')[0]] ?? { label: 'Platform', icon: 'capability' };
}
