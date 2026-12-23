import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  linkedSignal,
  signal,
} from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { AuditEntry, ProblemDetails, UsageToday } from '../../core/api.types';
import { isRetryable, toProblem } from '../../core/problem';
import { IconComponent } from '../../shared/ui/icon';
import { PageHeaderComponent } from '../../shared/ui/page-header';
import { ActivityChart } from './components/activity-chart';
import { ActivityFeed } from './components/activity-feed';
import { CapabilityTable } from './components/capability-table';
import { KpiTile } from './components/kpi-tile';
import { Range, bucketise } from './data/activity';

/**
 * What today's work has used and cost.
 *
 * A budget nobody can see is a budget that gets discovered by being refused, which is the worst
 * moment to learn about it. The figures here are the same ones the quota guard decides on, read
 * from the same store - a screen computing its own version would eventually disagree with the
 * thing actually stopping the work, and the disagreement would surface during an incident.
 *
 * Two distinctions the numbers have to keep, because collapsing either is how a dashboard starts
 * lying: **no limit is not a limit of zero**, and **nothing spent is not nothing priced**.
 */
@Component({
  selector: 'app-usage',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    DecimalPipe,
    IconComponent,
    PageHeaderComponent,
    KpiTile,
    ActivityChart,
    CapabilityTable,
    ActivityFeed,
  ],
  templateUrl: './usage.page.html',
  styleUrl: './usage.page.css',
})
export class UsagePage {
  private readonly api = inject(WorkbenchApi);

  protected readonly usage = signal<UsageToday | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal<ProblemDetails | null>(null);

  protected readonly isRetryable = isRetryable;

  /** Null until loaded, or when this caller may not read the audit trail. */
  protected readonly audit = signal<readonly AuditEntry[] | null>(null);
  protected readonly auditProblem = signal<ProblemDetails | null>(null);

  /** Opens on the window that actually has something in it; the user can still switch. */
  protected readonly range = linkedSignal<Range>(() => {
    const dayAgo = Date.now() - 86_400_000;
    return (this.audit() ?? []).some((e) => Date.parse(e.timestampUtc) >= dayAgo) ? '24h' : '14d';
  });

  /** When the trail was last read; every relative time and window is measured from it. */
  protected readonly now = signal(Date.now());

  /** The entries inside the chosen window, so every panel describes the same period. */
  protected readonly inRange = computed(() => {
    const since = this.now() - (this.range() === '24h' ? 1 : 14) * 86_400_000;
    return (this.audit() ?? []).filter((entry) => Date.parse(entry.timestampUtc) >= since);
  });

  protected readonly buckets = computed(() => bucketise(this.inRange(), this.range(), this.now()));

  protected readonly totals = computed(() => this.buckets().map((b) => b.total));
  protected readonly failures = computed(() => this.buckets().map((b) => b.failed));
  protected readonly successes = computed(() =>
    this.buckets().map((b) => (b.total ? b.succeeded / b.total : 0)),
  );

  protected readonly failedCount = computed(() => this.failures().reduce((a, b) => a + b, 0));

  protected readonly successRate = computed(() => {
    const total = this.totals().reduce((a, b) => a + b, 0);
    const ok = this.buckets().reduce((a, b) => a + b.succeeded, 0);
    return total ? `${Math.round((ok / total) * 100)}%` : '—';
  });

  // Clamped at 1, so a tenant already over its allowance shows a full bar rather than one
  // overflowing its container. Being over is the state the number itself reports.
  protected readonly tokenShare = computed(() => this.share(
    this.usage()?.tokens.used ?? 0, this.usage()?.tokens.limit ?? null));

  protected readonly tenantShare = computed(() => this.share(
    this.usage()?.spend.tenant ?? 0, this.usage()?.spend.tenantLimit ?? null));

  protected readonly userShare = computed(() => this.share(
    this.usage()?.spend.user ?? 0, this.usage()?.spend.userLimit ?? null));

  protected readonly tokenLabel = computed(() =>
    `${Math.round(this.tokenShare() * 100)}% of the token allowance used`);

  protected readonly tenantLabel = computed(() =>
    `${Math.round(this.tenantShare() * 100)}% of the tenant spending allowance used`);

  protected readonly userLabel = computed(() =>
    `${Math.round(this.userShare() * 100)}% of your spending allowance used`);

  constructor() {
    void this.load();
  }

  private async loadAudit(): Promise<void> {
    this.auditProblem.set(null);

    try {
      const response = await firstValueFrom(this.api.audit());
      this.now.set(Date.now());
      this.audit.set(response.entries);
    } catch (error: unknown) {
      // The meters do not depend on the trail, so its failure stays in its own panel.
      this.audit.set(null);
      this.auditProblem.set(toProblem(error));
    }
  }

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.problem.set(null);
    void this.loadAudit();

    try {
      this.usage.set(await firstValueFrom(this.api.usageToday()));
    } catch (error: unknown) {
      this.problem.set(toProblem(error));
    } finally {
      this.loading.set(false);
    }
  }

  private share(used: number, limit: number | null): number {
    return limit === null || limit <= 0 ? 0 : Math.min(1, used / limit);
  }
}
