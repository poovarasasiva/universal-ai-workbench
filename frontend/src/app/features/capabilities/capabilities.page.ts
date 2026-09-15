import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { CapabilityPolicyRow, PolicyRule, ProblemDetails } from '../../core/api.types';
import { isRetryable, toProblem } from '../../core/problem';
import { Session } from '../../core/session';
import { IconComponent } from '../../core/ui/icon';
import { PageHeaderComponent } from '../../core/ui/page-header';
import { EmptyStateComponent } from '../../core/ui/empty-state';
import { RiskIndicatorComponent } from './risk-indicator';

/** The rule being composed, flat because the form edits one condition. */
interface RuleDraft {
  name: string;
  field: string;
  operator: PolicyRule['conditions'][number]['operator'];
  value: string;
  effect: PolicyRule['effect'];
  approverRole: string;
  approvalsRequired: number;
  timeoutAction: PolicyRule['timeoutAction'];
}

const EMPTY_DRAFT: RuleDraft = {
  name: '',
  field: '',
  operator: 'GreaterThan',
  value: '',
  effect: 'RequireApproval',
  approverRole: 'Admin',
  approvalsRequired: 1,
  timeoutAction: 'Reject',
};

/** A capability as the read-only view needs it, for a caller without admin.manage. */
interface VisibleCapability {
  readonly name: string;
  readonly description: string;
  readonly risk: string;
  readonly requiresApproval: boolean;
}

/**
 * Capability administration.
 *
 * A permission mapper rather than a list: what each capability is, what it needs, and what this
 * tenant has decided about it.
 *
 * Every control here can only take access away, and that asymmetry is stated on the page itself
 * rather than only in the code. An administrator looking at a row of role chips will reasonably
 * assume ticking one grants something - and it does not. It adds a condition on top of the
 * permission the caller must already hold. A screen that leaves that ambiguous invites someone to
 * tick Viewer on a high-risk capability and believe they have delegated it.
 */
@Component({
  selector: 'app-capabilities',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    DatePipe,
    IconComponent,
    PageHeaderComponent,
    EmptyStateComponent,
    RiskIndicatorComponent,
  ],
  template: `
    <app-page-header
      title="Capabilities"
      subtitle="Everything the assistant can do on your behalf, and what this tenant has decided about each one."
    >
      @if (canAdminister()) {
        <button
          class="subtle small icon-only"
          (click)="load()"
          [disabled]="loading()"
          aria-label="Refresh"
          title="Refresh"
        >
          <app-icon name="refresh" [size]="14" [class.spin]="loading()" />
        </button>
      }
    </app-page-header>

    @if (!canAdminister()) {
      <div class="notice info">
        <app-icon name="info" [size]="15" />
        <span>
          You are seeing the capabilities your role can invoke. Changing what is available to the
          tenant needs the <span class="mono">admin.manage</span> permission.
        </span>
      </div>

      <div class="grid">
        @for (capability of visible(); track capability.name) {
          <div class="card tile">
            <div class="tile-head">
              <span class="mono name">{{ capability.name }}</span>
              <app-risk-indicator [risk]="capability.risk" />
            </div>
            <p class="desc">{{ capability.description }}</p>
            @if (capability.requiresApproval) {
              <div class="approval">
                <app-icon name="approvals" [size]="12" />
                A person must approve this before it runs
              </div>
            }
          </div>
        }
      </div>
    } @else {
      <div class="notice info rule">
        <app-icon name="guardrail" [size]="16" />
        <div>
          <strong>These settings can only restrict.</strong>
          Turning a capability on does not grant anyone permission they do not already hold, and
          restricting to a role adds a condition rather than delegating access. To give someone a
          permission, change their role.
        </div>
      </div>

      @if (problem(); as failure) {
        <div class="notice error">
          <app-icon name="failed" [size]="14" />
          <div>
            <strong>{{ failure.title }}</strong>
            <div>{{ failure.detail }}</div>
            @if (isRetryable(failure)) {
              <button class="secondary small retry" (click)="load()" [disabled]="loading()">
                <app-icon name="refresh" [size]="13" [class.spin]="loading()" />
                Try again
              </button>
            }
          </div>
        </div>
      }

      <div class="card-head">
        <span class="dim summary">
          {{ rows().length }} capabilities
          @if (restrictedCount() > 0) {
            &middot; <strong>{{ restrictedCount() }} restricted</strong>
          }
        </span>
      </div>

      @if (rows().length === 0 && !loading() && !problem()) {
        <!-- Only when the list genuinely loaded and was empty. Saying "no capabilities are
             registered" after a failed request states something false and alarming about the
             deployment, when the truth is that we do not know. -->
        <app-empty-state
          icon="capabilities"
          title="No capabilities are registered"
          detail="This deployment exposes nothing the assistant can call."
        />
      } @else if (rows().length > 0) {
        <div class="stack">
          @for (row of rows(); track row.name) {
            <div class="card row-card" [class.off]="!row.enabled">
              <div class="main">
                <div class="identity">
                  <span class="mono name">{{ row.name }}</span>

                  @if (row.configured) {
                    <span class="configured" title="Configured for this tenant">
                      <app-icon name="guardrail" [size]="11" />
                      configured
                    </span>
                  }
                </div>

                <p class="desc">{{ row.description }}</p>

                <div class="facts">
                  <app-risk-indicator [risk]="row.risk" />

                  <span class="fact" title="The permission a caller must already hold">
                    <app-icon name="user" [size]="12" />
                    <span class="mono">{{ row.requiredPermission }}</span>
                  </span>

                  @if (row.requiresApproval) {
                    <span class="fact approval">
                      <app-icon name="approvals" [size]="12" />
                      needs approval
                    </span>
                  }

                  @if (row.updatedBy) {
                    <span class="fact dim">
                      changed by {{ row.updatedBy }}
                      @if (row.updatedAt) {
                        &middot; {{ row.updatedAt | date: 'd MMM, HH:mm' }}
                      }
                    </span>
                  }
                </div>
              </div>

              <div class="controls">
                <div class="available">
                  <span class="control-label">Available</span>
                  <button
                    class="toggle"
                    [class.on]="row.enabled"
                    [disabled]="saving() === row.name"
                    (click)="setEnabled(row, !row.enabled)"
                    [attr.aria-pressed]="row.enabled"
                    [attr.aria-label]="(row.enabled ? 'Disable ' : 'Enable ') + row.name"
                  >
                    <span class="knob">
                      @if (saving() === row.name) {
                        <app-icon name="running" [size]="10" class="spin" />
                      }
                    </span>
                  </button>
                </div>

                <div class="restriction">
                  <span class="control-label">
                    Restrict to roles
                    <span
                      class="help"
                      title="Empty means the required permission alone governs access. Choosing roles narrows it further — it never grants anything."
                    >
                      <app-icon name="help" [size]="11" />
                    </span>
                  </span>

                  <div class="roles">
                    @for (role of roles(); track role) {
                      <button
                        class="role"
                        [class.picked]="row.allowedRoles.includes(role)"
                        [disabled]="!row.enabled || saving() === row.name"
                        (click)="toggleRole(row, role)"
                        [attr.aria-pressed]="row.allowedRoles.includes(role)"
                      >
                        @if (row.allowedRoles.includes(role)) {
                          <app-icon name="check" [size]="11" />
                        }
                        {{ role }}
                      </button>
                    }
                  </div>

                  <p class="state">
                    @if (!row.enabled) {
                      Turned off for everyone in this tenant.
                    } @else if (row.allowedRoles.length === 0) {
                      Anyone holding <span class="mono">{{ row.requiredPermission }}</span> may use
                      it.
                    } @else {
                      Only {{ row.allowedRoles.join(', ') }} &mdash; and only if they already hold
                      <span class="mono">{{ row.requiredPermission }}</span
                      >.
                    }
                  </p>
                </div>

              </div>

              <div class="rules">
                <span class="control-label">
                  Conditional rules
                  <span
                    class="help"
                    title="Applied after the checks above, and only able to tighten. A rule can require approval or refuse; none can permit something already refused."
                  >
                    <app-icon name="help" [size]="11" />
                  </span>
                  @if (row.version > 1) {
                    <span
                      class="version"
                      title="Recorded against decisions made under these rules"
                    >
                      v{{ row.version }}
                    </span>
                  }
                </span>

                @for (rule of row.rules; track rule.name) {
                  <div class="rule-row">
                    <div class="rule-text">
                      <span class="rule-name">{{ rule.name }}</span>
                      <span class="rule-detail">{{ describe(rule) }}</span>
                    </div>
                    <button
                      class="subtle small icon-only"
                      [disabled]="saving() === row.name"
                      (click)="removeRule(row, rule)"
                      [attr.aria-label]="'Remove rule ' + rule.name"
                      title="Remove this rule"
                    >
                      <app-icon name="close" [size]="12" />
                    </button>
                  </div>
                } @empty {
                  <p class="state dim">
                    No conditional rules. The switch and the role list above are all that applies.
                  </p>
                }

                @if (adding() === row.name) {
                  <div class="rule-form">
                    <input
                      class="rule-input name"
                      [value]="draft().name"
                      (input)="edit('name', $event)"
                      placeholder="Why this rule exists, e.g. large refunds need two managers"
                      aria-label="Rule name"
                    />

                    <div class="rule-grid">
                      <input
                        class="rule-input"
                        [value]="draft().field"
                        (input)="edit('field', $event)"
                        placeholder="argument.amount"
                        aria-label="Field"
                      />
                      <select
                        class="rule-input"
                        [value]="draft().operator"
                        (change)="edit('operator', $event)"
                        aria-label="Operator"
                      >
                        @for (operator of operators; track operator) {
                          <option [value]="operator" [selected]="operator === draft().operator">{{ operator }}</option>
                        }
                      </select>
                      <input
                        class="rule-input"
                        [value]="draft().value"
                        (input)="edit('value', $event)"
                        placeholder="5000"
                        aria-label="Value"
                      />
                    </div>

                    <p class="hint dim">
                      Leave the field blank to apply the rule to every call. A field nothing
                      supplies never matches, so a typo makes the rule do nothing at all.
                    </p>

                    <div class="rule-grid">
                      <select
                        class="rule-input"
                        [value]="draft().effect"
                        (change)="edit('effect', $event)"
                        aria-label="Effect"
                      >
                        @for (effect of effects; track effect) {
                          <option [value]="effect" [selected]="effect === draft().effect">{{ effect }}</option>
                        }
                      </select>

                      @if (draft().effect === 'Escalate') {
                        <select
                          class="rule-input"
                          [value]="draft().approverRole"
                          (change)="edit('approverRole', $event)"
                          aria-label="Approver role"
                        >
                          @for (role of approverRoles(); track role) {
                            <option [value]="role" [selected]="role === draft().approverRole">{{ role }}</option>
                          }
                        </select>
                      }

                      @if (needsApproval()) {
                        <input
                          class="rule-input"
                          type="number"
                          min="1"
                          max="5"
                          [value]="draft().approvalsRequired"
                          (input)="edit('approvalsRequired', $event)"
                          aria-label="Approvals required"
                        />
                      }
                    </div>

                    @if (needsApproval()) {
                      <label class="rule-timeout">
                        If nobody decides in time
                        <select
                          class="rule-input"
                          [value]="draft().timeoutAction"
                          (change)="edit('timeoutAction', $event)"
                          aria-label="Timeout action"
                        >
                          @for (action of timeoutActions; track action) {
                            <option [value]="action" [selected]="action === draft().timeoutAction">{{ action }}</option>
                          }
                        </select>
                        <span class="dim">&mdash; none of these approve it.</span>
                      </label>
                    }

                    <div class="rule-actions">
                      <button
                        class="primary small"
                        [disabled]="!draft().name.trim() || saving() === row.name"
                        (click)="addRule(row)"
                      >
                        Add rule
                      </button>
                      <button class="subtle small" (click)="adding.set(null)">Cancel</button>
                    </div>
                  </div>
                } @else {
                  <button
                    class="secondary small add-rule"
                    [disabled]="saving() === row.name"
                    (click)="startAdding(row)"
                  >
                    Add a rule
                  </button>
                }
              </div>
            </div>
          }
        </div>
      }
    }
  `,
  styleUrl: './capabilities.page.css',
})
export class CapabilitiesPage {
  private readonly api = inject(WorkbenchApi);
  private readonly session = inject(Session);

  protected readonly rows = signal<readonly CapabilityPolicyRow[]>([]);
  protected readonly roles = signal<readonly string[]>([]);
  protected readonly visible = signal<readonly VisibleCapability[]>([]);
  protected readonly loading = signal(false);
  protected readonly saving = signal<string | null>(null);
  protected readonly problem = signal<ProblemDetails | null>(null);

  protected readonly canAdminister = computed(() => this.session.has('admin.manage'));

  protected readonly isRetryable = isRetryable;

  protected readonly adding = signal<string | null>(null);
  protected readonly draft = signal<RuleDraft>(EMPTY_DRAFT);

  protected readonly operators = [
    'GreaterThan',
    'LessThan',
    'Equals',
    'NotEquals',
    'Contains',
    'Has',
  ] as const;

  protected readonly effects = ['Allow', 'RequireApproval', 'Escalate', 'Deny'] as const;

  /** No Approve. A timeout is the absence of a decision, not consent to the action. */
  protected readonly timeoutActions = ['Reject', 'Escalate', 'Cancel'] as const;

  protected readonly needsApproval = computed(
    () => this.draft().effect === 'RequireApproval' || this.draft().effect === 'Escalate',
  );

  /**
   * Roles that can be named as approvers.
   *
   * Only Admin holds highrisk.execute in the default role map, and the server refuses a rule
   * naming a role that cannot decide approvals - such a rule would produce a request nobody could
   * ever action. Offering the full role list here would let someone pick one and be refused for a
   * reason the screen never hinted at.
   */
  protected readonly approverRoles = computed(() => this.roles().filter((role) => role === 'Admin'));

  protected readonly restrictedCount = computed(
    () => this.rows().filter((row) => !row.enabled || row.allowedRoles.length > 0).length,
  );

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.problem.set(null);

    try {
      if (this.canAdminister()) {
        const response = await firstValueFrom(this.api.capabilityPolicies());
        this.rows.set(response.capabilities);
        this.roles.set(response.roles);
      } else {
        const capabilities = await firstValueFrom(this.api.capabilities());

        this.visible.set(
          capabilities.map((capability) => ({
            name: capability.name,
            description: capability.description,
            risk: capability.risk,
            requiresApproval: capability.requiresApproval,
          })),
        );
      }
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected setEnabled(row: CapabilityPolicyRow, enabled: boolean): void {
    void this.save({ ...row, enabled });
  }

  /** Plain English for a stored rule, so the list reads as intent rather than as a data structure. */
  protected describe(rule: PolicyRule): string {
    const when =
      rule.conditions.length === 0
        ? 'Always'
        : 'When ' +
          rule.conditions
            .map((condition) => `${condition.field} ${this.phrase(condition.operator)} ${condition.value}`)
            .join(' and ');

    const approvers =
      rule.approvalsRequired > 1 ? `${rule.approvalsRequired} people must approve` : 'needs approval';

    const effect =
      rule.effect === 'Deny'
        ? 'refuse it'
        : rule.effect === 'Escalate'
          ? `${approvers} (${rule.approverRole ?? 'any approver'})`
          : rule.effect === 'RequireApproval'
            ? approvers
            : 'no objection';

    const timeout =
      rule.effect === 'Allow' || rule.effect === 'Deny'
        ? ''
        : ` \u00b7 if nobody decides: ${rule.timeoutAction.toLowerCase()}`;

    return `${when}, ${effect}${timeout}`;
  }

  private phrase(operator: string): string {
    switch (operator) {
      case 'GreaterThan':
        return 'is over';
      case 'LessThan':
        return 'is under';
      case 'Equals':
        return 'is';
      case 'NotEquals':
        return 'is not';
      case 'Contains':
        return 'contains';
      default:
        return 'has';
    }
  }

  protected startAdding(row: CapabilityPolicyRow): void {
    this.draft.set(EMPTY_DRAFT);
    this.adding.set(row.name);
  }

  protected edit(key: keyof RuleDraft, event: Event): void {
    const value = (event.target as HTMLInputElement | HTMLSelectElement).value;

    this.draft.update((draft) => ({
      ...draft,
      [key]: key === 'approvalsRequired' ? Math.max(1, Math.min(5, Number(value) || 1)) : value,
    }));
  }

  protected addRule(row: CapabilityPolicyRow): void {
    const draft = this.draft();

    const rule: PolicyRule = {
      name: draft.name.trim(),
      // An empty field means no condition: the rule applies to every call, which is a legitimate
      // way to say "this capability always needs approval here".
      conditions: draft.field.trim()
        ? [{ field: draft.field.trim(), operator: draft.operator, value: draft.value.trim() }]
        : [],
      effect: draft.effect,
      approverRole: draft.effect === 'Escalate' ? draft.approverRole : null,
      approvalsRequired: this.needsApproval() ? draft.approvalsRequired : 1,
      timeoutAction: draft.timeoutAction,
    };

    this.adding.set(null);
    void this.save({ ...row, rules: [...row.rules, rule] });
  }

  protected removeRule(row: CapabilityPolicyRow, rule: PolicyRule): void {
    void this.save({ ...row, rules: row.rules.filter((existing) => existing !== rule) });
  }

  protected toggleRole(row: CapabilityPolicyRow, role: string): void {
    const allowedRoles = row.allowedRoles.includes(role)
      ? row.allowedRoles.filter((existing) => existing !== role)
      : [...row.allowedRoles, role];

    void this.save({ ...row, allowedRoles });
  }

  /**
   * Saves immediately rather than collecting changes behind a Save button.
   *
   * A permission screen with unsaved state is a screen where someone flips a switch, walks away,
   * and believes a capability is off when it is still on. The round trip is one request, and the
   * row shows its own progress while it is in flight.
   */
  private async save(row: CapabilityPolicyRow): Promise<void> {
    this.saving.set(row.name);
    this.problem.set(null);

    // Optimistic, so the control answers immediately - and reverted from the server's response
    // rather than assumed, because the server may reject what was asked for.
    const previous = this.rows();

    this.rows.update((rows) =>
      rows.map((existing) => (existing.name === row.name ? row : existing)),
    );

    try {
      // The rules go with every save, including a plain on/off toggle. The endpoint treats an
      // absent list as "no rules", so omitting them here would delete the tenant's rules whenever
      // somebody flipped a switch - which is what this call used to do.
      await firstValueFrom(
        this.api.updateCapabilityPolicy(row.name, row.enabled, row.allowedRoles, row.rules),
      );

      this.rows.update((rows) =>
        rows.map((existing) =>
          existing.name === row.name
            ? {
                ...existing,
                configured: true,
                version: existing.version + 1,
                updatedBy: this.session.current()?.userId ?? null,
                updatedAt: new Date().toISOString(),
              }
            : existing,
        ),
      );
    } catch (error: unknown) {
      this.rows.set(previous);
      this.problem.set(toProblem(error));
    } finally {
      this.saving.set(null);
    }
  }
}
