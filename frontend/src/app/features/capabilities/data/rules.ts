import { PolicyRule } from '../../../core/api.types';

/** The rule being composed. One condition, or none for "every time". */
export interface RuleDraft {
  readonly field: string;
  readonly operator: PolicyRule['conditions'][number]['operator'];
  readonly value: string;
  readonly effect: 'RequireApproval' | 'Deny';
  readonly approvals: number;
}

export const EMPTY_DRAFT: RuleDraft = {
  field: '',
  operator: 'Equals',
  value: '',
  effect: 'RequireApproval',
  approvals: 1,
};

const PHRASES: Record<string, string> = {
  GreaterThan: 'is more than',
  LessThan: 'is less than',
  Equals: 'is',
  NotEquals: 'is not',
  Contains: 'contains',
  Has: 'includes',
};

/** orderCode → order code; argument.orderCode → the order code. */
export function fieldLabel(field: string): string {
  if (field === 'caller.role') {
    return 'the person’s role';
  }

  if (field === 'time.hour') {
    return 'the hour (UTC)';
  }

  return field.replace(/^argument\./, '').replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase();
}

export function operatorsFor(field: string): { value: RuleDraft['operator']; label: string }[] {
  const operators: RuleDraft['operator'][] =
    field === 'caller.role'
      ? ['Equals', 'NotEquals']
      : field === 'time.hour'
        ? ['GreaterThan', 'LessThan', 'Equals']
        : ['Equals', 'NotEquals', 'Contains', 'GreaterThan', 'LessThan'];

  return operators.map((value) => ({ value, label: PHRASES[value] }));
}

/** A rule as a sentence, which also serves as its name in the audit trail. */
export function describeRule(rule: Pick<PolicyRule, 'conditions' | 'effect' | 'approvalsRequired'>): string {
  const when = rule.conditions.length
    ? 'When ' +
      rule.conditions.map((c) => `${fieldLabel(c.field)} ${PHRASES[c.operator]} ${c.value}`).join(' and ')
    : 'Every time';

  const then =
    rule.effect === 'Deny'
      ? 'block it'
      : rule.effect === 'Allow'
        ? 'do nothing extra'
        : rule.approvalsRequired > 1
          ? `ask ${rule.approvalsRequired} people to approve`
          : 'ask for approval';

  return `${when}, ${then}`;
}

export function isComplete(draft: RuleDraft): boolean {
  return draft.field === '' || draft.value.trim() !== '';
}

export function toRule(draft: RuleDraft): PolicyRule {
  const rule = {
    conditions: draft.field
      ? [{ field: draft.field, operator: draft.operator, value: draft.value.trim() }]
      : [],
    effect: draft.effect,
    approverRole: null,
    approvalsRequired: draft.effect === 'Deny' ? 1 : draft.approvals,
    // A timeout is the absence of a decision, so it never approves.
    timeoutAction: 'Reject' as const,
  };

  return { name: describeRule(rule), ...rule };
}
