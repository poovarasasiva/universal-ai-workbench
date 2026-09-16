import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { firstValueFrom } from 'rxjs';
import { WorkbenchApi } from '../../core/workbench.api';
import { ProblemDetails, UsageToday } from '../../core/api.types';
import { isRetryable, toProblem } from '../../core/problem';
import { IconComponent } from '../../core/ui/icon';
import { PageHeaderComponent } from '../../core/ui/page-header';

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
  imports: [DecimalPipe, IconComponent, PageHeaderComponent],
  template: `
    <app-page-header
      title="Usage today"
      subtitle="What this tenant has spent since midnight UTC, against whatever limits apply."
    >
      <button
        class="subtle small icon-only"
        (click)="load()"
        [disabled]="loading()"
        aria-label="Refresh"
        title="Refresh"
      >
        <app-icon name="refresh" [size]="14" [class.spin]="loading()" />
      </button>
    </app-page-header>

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

    @if (usage(); as today) {
      <!-- Said plainly rather than shown as a zero. A local deployment spends nothing because
           nothing is priced, and a bare "0.00" reads as a broken meter. -->
      @if (!today.priced) {
        <div class="notice info">
          <app-icon name="info" [size]="15" />
          <span>
            No model in this deployment has a price configured, so spend is reported as zero
            because nothing costs anything — not because nothing has run. Token use below is
            still real.
          </span>
        </div>
      }

      <div class="grid">
        <div class="card meter">
          <div class="meter-head">
            <span class="label">Tokens</span>
            @if (today.tokens.limit === null) {
              <span class="unlimited">no limit set</span>
            }
          </div>

          <div class="value">{{ today.tokens.used | number }}</div>

          @if (today.tokens.limit !== null) {
            <div class="bar" role="img" [attr.aria-label]="tokenLabel()">
              <div class="fill" [class.warn]="tokenShare() > 0.8" [style.width.%]="tokenShare() * 100"></div>
            </div>
            <div class="foot">
              of {{ today.tokens.limit | number }} &middot;
              {{ today.tokens.remaining | number }} left
            </div>
          } @else {
            <div class="foot dim">Counted, not capped.</div>
          }
        </div>

        <div class="card meter">
          <div class="meter-head">
            <span class="label">Tenant spend</span>
            @if (today.spend.tenantLimit === null) {
              <span class="unlimited">no limit set</span>
            }
          </div>

          <div class="value">{{ today.spend.tenant | number: '1.2-4' }} {{ today.currency }}</div>

          @if (today.spend.tenantLimit !== null) {
            <div class="bar" role="img" [attr.aria-label]="tenantLabel()">
              <div class="fill" [class.warn]="tenantShare() > 0.8" [style.width.%]="tenantShare() * 100"></div>
            </div>
            <div class="foot">of {{ today.spend.tenantLimit | number: '1.2-4' }}</div>
          } @else {
            <div class="foot dim">Counted, not capped.</div>
          }
        </div>

        <div class="card meter">
          <div class="meter-head">
            <span class="label">Your spend</span>
            @if (today.spend.userLimit === null) {
              <span class="unlimited">no limit set</span>
            }
          </div>

          <div class="value">{{ today.spend.user | number: '1.2-4' }} {{ today.currency }}</div>

          @if (today.spend.userLimit !== null) {
            <div class="bar" role="img" [attr.aria-label]="userLabel()">
              <div class="fill" [class.warn]="userShare() > 0.8" [style.width.%]="userShare() * 100"></div>
            </div>
            <div class="foot">of {{ today.spend.userLimit | number: '1.2-4' }}</div>
          } @else {
            <div class="foot dim">Counted, not capped.</div>
          }
        </div>
      </div>

      <p class="note">
        Everything here resets at midnight UTC — one moment for every tenant, rather than a
        different one for each. Only priced model calls count towards spend, so the figure is a
        floor on the bill and never an overstatement.
      </p>
    }
  `,
  styleUrl: './usage.page.css',
})
export class UsagePage {
  private readonly api = inject(WorkbenchApi);

  protected readonly usage = signal<UsageToday | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal<ProblemDetails | null>(null);

  protected readonly isRetryable = isRetryable;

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

  protected async load(): Promise<void> {
    this.loading.set(true);
    this.problem.set(null);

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
