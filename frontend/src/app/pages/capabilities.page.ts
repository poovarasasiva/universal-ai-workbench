import { Component, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../core/workbench.api';
import { CapabilityPolicyRow, ProblemDetails } from '../core/api.types';
import { toProblem } from '../core/conversation';
import { Session } from '../core/session';
import { IconComponent } from '../core/icons';

/**
 * Capability administration.
 *
 * The screen is a permission mapper rather than a list: what each capability is, what it needs,
 * and what this tenant has decided about it. Every control here can only take access away.
 *
 * That asymmetry is worth stating on the page itself, not just in the code. An administrator
 * looking at a row with role checkboxes will reasonably assume ticking one grants something -
 * and it does not. It adds a condition on top of the permission the caller must already hold.
 * A screen that leaves that ambiguous invites someone to tick Viewer on a high-risk capability
 * and believe they have delegated it.
 */
@Component({
  selector: 'app-capabilities',
  imports: [DatePipe, IconComponent],
  template: `
    <h1>Capabilities</h1>
    <p class="subtitle">
      Everything the assistant can do on your behalf, and what this tenant has decided about each
      one.
    </p>

    @if (!session.has('admin.manage')) {
      <!-- Without admin.manage this is the read-only view it always was: the capabilities the
           caller could personally invoke, filtered by their own permissions. -->
      <div class="notice info">
        You are seeing the capabilities your role can invoke. Changing what is available to the
        tenant needs the <span class="mono">admin.manage</span> permission.
      </div>

      <div class="card" style="padding:0;overflow:hidden">
        <table>
          <thead>
            <tr><th>Capability</th><th>Risk</th><th>Approval</th></tr>
          </thead>
          <tbody>
            @for (capability of visible(); track capability.name) {
              <tr>
                <td>
                  <div class="mono name">{{ capability.name }}</div>
                  <div class="dim desc">{{ capability.description }}</div>
                </td>
                <td><span class="badge" [class]="riskClass(capability.risk)">{{ capability.risk }}</span></td>
                <td>{{ capability.requiresApproval ? 'Required' : '—' }}</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    } @else {
      <div class="notice info">
        <strong>These settings can only restrict.</strong>
        Turning a capability on does not grant anyone permission they do not already hold, and
        restricting to a role adds a condition rather than delegating access. To give someone a
        permission, change their role.
      </div>

      @if (problem(); as failure) {
        <div class="notice error">
          <strong>{{ failure.title }}</strong>
          <div>{{ failure.detail }}</div>
        </div>
      }

      <div class="card-head">
        <span class="dim">
          {{ rows().length }} capabilities &middot;
          {{ restrictedCount() }} restricted
        </span>
        <button class="secondary small" (click)="load()" [disabled]="loading()">
          {{ loading() ? 'Loading...' : 'Refresh' }}
        </button>
      </div>

      <div class="card" style="padding:0;overflow:hidden">
        <table class="mapper">
          <thead>
            <tr>
              <th>Capability</th>
              <th>Risk</th>
              <th>Requires</th>
              <th>Available</th>
              <th>Restricted to roles</th>
              <th></th>
            </tr>
          </thead>
          <tbody>
            @for (row of rows(); track row.name) {
              <tr [class.off]="!row.enabled">
                <td>
                  <div class="mono name">{{ row.name }}</div>
                  <div class="dim desc">{{ row.description }}</div>
                  @if (row.updatedBy) {
                    <div class="dim changed">
                      changed by {{ row.updatedBy }}
                      @if (row.updatedAt) { &middot; {{ row.updatedAt | date: 'd MMM, HH:mm' }} }
                    </div>
                  }
                </td>

                <td>
                  <span class="badge" [class]="riskClass(row.risk)">{{ row.risk }}</span>
                  @if (row.requiresApproval) {
                    <div class="dim approval">approval required</div>
                  }
                </td>

                <td class="mono dim perm">{{ row.requiredPermission }}</td>

                <td>
                  <button
                    class="toggle"
                    [class.on]="row.enabled"
                    [disabled]="saving() === row.name"
                    (click)="setEnabled(row, !row.enabled)"
                    [attr.aria-pressed]="row.enabled"
                    [attr.aria-label]="(row.enabled ? 'Disable ' : 'Enable ') + row.name"
                  >
                    <span class="knob"></span>
                  </button>
                </td>

                <td>
                  <div class="roles">
                    @for (role of roles(); track role) {
                      <button
                        class="role"
                        [class.picked]="row.allowedRoles.includes(role)"
                        [disabled]="!row.enabled || saving() === row.name"
                        (click)="toggleRole(row, role)"
                      >
                        {{ role }}
                      </button>
                    }
                  </div>
                  @if (row.allowedRoles.length === 0) {
                    <div class="dim hint">No role restriction &mdash; the permission alone governs</div>
                  }
                </td>

                <td class="status">
                  @if (saving() === row.name) {
                    <span class="spin"></span>
                  } @else if (row.configured) {
                    <span title="Configured for this tenant"><app-icon name="shield" [size]="14" /></span>
                  }
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>

      @if (rows().length === 0 && !loading()) {
        <div class="empty">No capabilities are registered in this deployment.</div>
      }
    }
  `,
  styles: [
    `
      .name {
        font-weight: 600;
        font-size: 13px;
        color: var(--text);
      }

      .desc {
        max-width: 46ch;
        margin-top: 2px;
        font-size: 12px;
      }

      .changed,
      .approval,
      .hint {
        margin-top: 4px;
        font-size: 11px;
      }

      .perm {
        white-space: nowrap;
      }

      tr.off {
        background: var(--n10);
      }

      /* The name stays legible when a capability is off - it is still the thing being read,
         and greying it out would make the row hard to scan for the person turning it back on. */
      tr.off .desc,
      tr.off .perm {
        opacity: 0.55;
      }

      /* ---- Toggle ---- */

      button.toggle {
        position: relative;
        width: 34px;
        height: 18px;
        padding: 0;
        border-radius: 9px;
        background: var(--n50);
        transition: background-color 0.12s ease;
      }

      button.toggle.on {
        background: var(--g400);
      }

      button.toggle .knob {
        position: absolute;
        top: 2px;
        left: 2px;
        width: 14px;
        height: 14px;
        border-radius: 50%;
        background: #fff;
        transition: transform 0.12s ease;
      }

      button.toggle.on .knob {
        transform: translateX(16px);
      }

      /* ---- Role chips ---- */

      .roles {
        display: flex;
        flex-wrap: wrap;
        gap: 4px;
      }

      button.role {
        height: 22px;
        padding: 0 8px;
        border: 1px solid var(--border);
        border-radius: 11px;
        background: var(--surface);
        color: var(--text-subtlest);
        font-size: 11.5px;
        font-weight: 500;
      }

      button.role:hover:not(:disabled) {
        border-color: var(--b100);
        color: var(--text);
      }

      button.role.picked {
        background: var(--b400);
        border-color: var(--b400);
        color: #fff;
      }

      button.role:disabled {
        opacity: 0.45;
      }

      .status {
        color: var(--b400);
        text-align: center;
      }

      .spin {
        display: inline-block;
        width: 12px;
        height: 12px;
        border: 2px solid var(--b75);
        border-top-color: var(--b400);
        border-radius: 50%;
        animation: spin 0.7s linear infinite;
      }

      @keyframes spin {
        to { transform: rotate(360deg); }
      }
    `,
  ],
})
export class CapabilitiesPage {
  private readonly api = inject(WorkbenchApi);
  protected readonly session = inject(Session);

  protected readonly rows = signal<CapabilityPolicyRow[]>([]);
  protected readonly roles = signal<string[]>([]);
  protected readonly visible = signal<{ name: string; description: string; risk: string; requiresApproval: boolean }[]>([]);
  protected readonly loading = signal(false);
  protected readonly saving = signal<string | null>(null);
  protected readonly problem = signal<ProblemDetails | null>(null);

  constructor() {
    void this.load();
  }

  protected restrictedCount(): number {
    return this.rows().filter((row) => !row.enabled || row.allowedRoles.length > 0).length;
  }

  protected riskClass(risk: string): string {
    switch (risk) {
      case 'Critical':
        return 'danger';
      case 'HighRiskWrite':
        return 'warn';
      case 'LowRiskWrite':
        return 'info';
      default:
        return 'ok';
    }
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.problem.set(null);

    try {
      if (this.session.has('admin.manage')) {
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
   * row shows a spinner while it is in flight.
   */
  private async save(row: CapabilityPolicyRow): Promise<void> {
    this.saving.set(row.name);
    this.problem.set(null);

    // Optimistic, so the toggle answers immediately - and reverted from the server's response
    // rather than assumed, because the server may reject what was asked for.
    const previous = this.rows();
    this.rows.update((rows) => rows.map((existing) => (existing.name === row.name ? row : existing)));

    try {
      await firstValueFrom(this.api.updateCapabilityPolicy(row.name, row.enabled, row.allowedRoles));

      this.rows.update((rows) =>
        rows.map((existing) =>
          existing.name === row.name
            ? { ...existing, configured: true, updatedBy: this.session.current()?.userId ?? null, updatedAt: new Date().toISOString() }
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
