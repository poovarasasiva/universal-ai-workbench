import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { CapabilityAccess, CapabilityPolicyRow, ProblemDetails } from '../../core/api.types';
import { toProblem } from '../../core/problem';
import { Session } from '../../core/session';
import { WorkbenchApi } from '../../core/workbench.api';
import { IconComponent } from '../../shared/ui/icon';
import { PageHeaderComponent } from '../../shared/ui/page-header';
import { AccessLanes } from './components/access-lanes';
import { AccessMatrix } from './components/access-matrix';
import { CapabilityDrawer, PolicyChange } from './components/capability-drawer';
import { RoleLens } from './components/role-lens';
import { answerFor, rolesAfterToggle, titleOf } from './data/access';

/**
 * Who can do what. A role lens at the top answers for one person, the matrix compares everyone,
 * and a side panel changes one capability. Changes save at once: a permission screen with unsaved
 * state is one where somebody believes a tool is off while it is still on.
 */
@Component({
  selector: 'app-capabilities',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, PageHeaderComponent, RoleLens, AccessLanes, AccessMatrix, CapabilityDrawer],
  templateUrl: './capabilities.page.html',
  styleUrl: './capabilities.page.css',
})
export class CapabilitiesPage {
  private readonly api = inject(WorkbenchApi);
  private readonly session = inject(Session);

  protected readonly access = signal<CapabilityAccess | null>(null);
  protected readonly loadProblem = signal<ProblemDetails | null>(null);
  protected readonly saveProblem = signal<ProblemDetails | null>(null);
  protected readonly saving = signal<string | null>(null);
  protected readonly savedName = signal<string | null>(null);
  protected readonly openName = signal<string | null>(null);
  protected readonly view = signal<'role' | 'everyone'>('role');
  protected readonly search = signal('');

  protected readonly mine = computed(() => this.session.current()?.roles ?? []);
  protected readonly role = signal(this.session.current()?.roles[0] ?? 'Admin');

  protected readonly rows = computed(() => {
    const term = this.search().trim().toLowerCase();
    const rows = this.access()?.capabilities ?? [];

    return term
      ? rows.filter((row) => `${titleOf(row.name)} ${row.name} ${row.description}`.toLowerCase().includes(term))
      : rows;
  });

  protected readonly opened = computed(
    () => this.access()?.capabilities.find((row) => row.name === this.openName()) ?? null,
  );

  protected readonly summaries = computed(() => {
    const access = this.access();

    return (access?.roles ?? []).map((role) => {
      const verdicts = access!.capabilities.map((row) => answerFor(row, role, access!).verdict);
      const can = verdicts.filter((verdict) => verdict === 'can').length;
      const approval = verdicts.filter((verdict) => verdict === 'approval').length;

      return { role, can, approval, cannot: verdicts.length - can - approval };
    });
  });

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.loadProblem.set(null);

    try {
      this.access.set(await firstValueFrom(this.api.capabilityAccess()));
    } catch (error: unknown) {
      this.loadProblem.set(toProblem(error));
    }
  }

  protected open(name: string | null): void {
    this.saveProblem.set(null);
    this.savedName.set(null);
    this.openName.set(name);
  }

  protected toggleRole(name: string, role: string): void {
    const access = this.access();
    const row = access?.capabilities.find((candidate) => candidate.name === name);

    if (access && row) {
      void this.save(row, { allowedRoles: rolesAfterToggle(row, role, access) });
    }
  }

  protected async save(row: CapabilityPolicyRow, change: PolicyChange): Promise<void> {
    const next = { ...row, ...change, ruleCount: (change.rules ?? row.rules).length };
    const previous = this.access();

    this.saving.set(row.name);
    this.savedName.set(null);
    this.saveProblem.set(null);
    this.replace(next);

    try {
      // Rules travel with every save: the server reads an absent list as "no rules".
      await firstValueFrom(
        this.api.updateCapabilityPolicy(row.name, next.enabled, next.allowedRoles, next.rules),
      );
      this.replace({
        ...next,
        updatedBy: this.session.current()?.userId ?? null,
        updatedAt: new Date().toISOString(),
      });
      this.savedName.set(row.name);
    } catch (error: unknown) {
      this.access.set(previous);
      this.saveProblem.set(toProblem(error));
    } finally {
      this.saving.set(null);
    }
  }

  private replace(row: CapabilityPolicyRow): void {
    this.access.update(
      (access) =>
        access && {
          ...access,
          capabilities: access.capabilities.map((existing) => (existing.name === row.name ? row : existing)),
        },
    );
  }
}
