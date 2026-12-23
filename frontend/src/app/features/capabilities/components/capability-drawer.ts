import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  afterNextRender,
  computed,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { DatePipe } from '@angular/common';
import { CapabilityAccess, CapabilityPolicyRow, PolicyRule, ProblemDetails } from '../../../core/api.types';
import { IconComponent } from '../../../shared/ui/icon';
import { RoleTag } from '../../../shared/ui/role-tag';
import { answerFor, isAdjustable, permissionName, rolesAfterToggle, titleOf } from '../data/access';
import { describeRule } from '../data/rules';
import { RiskIndicatorComponent } from '../risk-indicator';
import { RuleBuilder } from './rule-builder';

export interface PolicyChange {
  readonly enabled?: boolean;
  readonly allowedRoles?: string[];
  readonly rules?: PolicyRule[];
}

/** Everything about one capability, and the controls to change it, in a panel from the side. */
@Component({
  selector: 'app-capability-drawer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, IconComponent, RoleTag, RiskIndicatorComponent, RuleBuilder],
  templateUrl: './capability-drawer.html',
  styleUrl: './capability-drawer.css',
})
export class CapabilityDrawer {
  readonly row = input.required<CapabilityPolicyRow>();
  readonly access = input.required<CapabilityAccess>();
  readonly busy = input(false);
  readonly saved = input(false);
  readonly problem = input<ProblemDetails | null>(null);
  readonly changed = output<PolicyChange>();
  readonly closed = output<void>();

  protected readonly composing = signal(false);
  protected readonly title = computed(() => titleOf(this.row().name));
  protected readonly permission = computed(() => permissionName(this.row().requiredPermission));
  protected readonly describe = describeRule;

  protected readonly people = computed(() =>
    this.access().roles.map((role) => {
      const answer = answerFor(this.row(), role, this.access());

      return {
        role,
        ...answer,
        allowed: answer.verdict === 'can' || answer.verdict === 'approval',
        adjustable: isAdjustable(answer, role),
      };
    }),
  );

  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  constructor() {
    afterNextRender(() => {
      const dialog = this.dialog().nativeElement;
      // jsdom has no showModal, so tests fall back to the open attribute.
      dialog.showModal ? dialog.showModal() : dialog.setAttribute('open', '');
    });
  }

  protected toggleRole(role: string): void {
    this.changed.emit({ allowedRoles: rolesAfterToggle(this.row(), role, this.access()) });
  }

  protected addRule(rule: PolicyRule): void {
    this.composing.set(false);
    this.changed.emit({ rules: [...this.row().rules, rule] });
  }

  protected removeRule(rule: PolicyRule): void {
    this.changed.emit({ rules: this.row().rules.filter((existing) => existing !== rule) });
  }

  protected onBackdrop(event: MouseEvent): void {
    if (event.target === this.dialog().nativeElement) {
      this.closed.emit();
    }
  }
}
