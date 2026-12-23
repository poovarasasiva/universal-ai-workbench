import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { PolicyRule } from '../../../core/api.types';
import { EMPTY_DRAFT, RuleDraft, describeRule, fieldLabel, isComplete, operatorsFor, toRule } from '../data/rules';

/** A rule written as a sentence: when this, then that. Only fields the capability really has. */
@Component({
  selector: 'app-rule-builder',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="line">
      <span class="word">When</span>
      <select aria-label="What to check" (change)="setField($any($event.target).value)">
        <option value="" [selected]="!draft().field">every time</option>
        @for (field of fields(); track field) {
          <option [value]="field" [selected]="draft().field === field">{{ label(field) }}</option>
        }
      </select>
      @if (draft().field) {
        <select aria-label="Comparison" (change)="set({ operator: $any($event.target).value })">
          @for (option of operators(); track option.value) {
            <option [value]="option.value" [selected]="draft().operator === option.value">{{ option.label }}</option>
          }
        </select>
        @if (draft().field === 'caller.role') {
          <select aria-label="Role" (change)="set({ value: $any($event.target).value })">
            <option value="" disabled [selected]="!draft().value">choose a role</option>
            @for (role of roles(); track role) {
              <option [value]="role" [selected]="draft().value === role">{{ role }}</option>
            }
          </select>
        } @else {
          <input aria-label="Value" placeholder="value" [value]="draft().value" (input)="set({ value: $any($event.target).value })" />
        }
      }
    </div>
    <div class="line">
      <span class="word">Then</span>
      <select aria-label="What happens" (change)="set({ effect: $any($event.target).value })">
        <option value="RequireApproval" [selected]="draft().effect === 'RequireApproval'">ask for approval</option>
        <option value="Deny" [selected]="draft().effect === 'Deny'">block it</option>
      </select>
      @if (draft().effect === 'RequireApproval') {
        <select aria-label="How many approvals" (change)="set({ approvals: +$any($event.target).value })">
          @for (count of [1, 2, 3]; track count) {
            <option [value]="count" [selected]="draft().approvals === count">from {{ count }} {{ count === 1 ? 'admin' : 'different admins' }}</option>
          }
        </select>
      }
    </div>
    <p class="preview">{{ preview() }}</p>
    <div class="actions">
      <button type="button" class="small" [disabled]="!complete() || busy()" (click)="add()">
        {{ busy() ? 'Saving…' : 'Save rule' }}
      </button>
      <button type="button" class="subtle small" (click)="closed.emit()">Cancel</button>
    </div>
  `,
  styles: `
    :host { display: flex; flex-direction: column; gap: var(--s2); padding: var(--s3); border: 1px dashed var(--accent); border-radius: var(--radius); background: var(--surface-sunken); }
    .line { display: flex; flex-wrap: wrap; align-items: center; gap: var(--s2); }
    .word { width: 40px; color: var(--accent-text); font-weight: 700; font-size: 12.5px; }
    select, input { width: auto; min-width: 0; padding: 5px 8px; font-size: 12.5px; }
    input { width: 140px; }
    .preview { margin: 0; color: var(--text-subtle); font-size: 12.5px; font-style: italic; }
    .actions { display: flex; gap: var(--s2); }
  `,
})
export class RuleBuilder {
  readonly arguments = input.required<readonly string[]>();
  readonly roles = input.required<readonly string[]>();
  readonly busy = input(false);
  readonly saved = output<PolicyRule>();
  readonly closed = output<void>();

  protected readonly draft = signal<RuleDraft>(EMPTY_DRAFT);
  protected readonly label = fieldLabel;

  protected readonly fields = computed(() => [
    ...this.arguments().map((name) => `argument.${name}`),
    'caller.role',
    'time.hour',
  ]);
  protected readonly operators = computed(() => operatorsFor(this.draft().field));
  protected readonly complete = computed(() => isComplete(this.draft()));
  protected readonly preview = computed(() =>
    this.complete() ? describeRule(toRule(this.draft())) : 'Fill in the value to finish the rule.',
  );

  protected set(change: Partial<RuleDraft>): void {
    this.draft.update((draft) => ({ ...draft, ...change }));
  }

  /** A new field has its own comparisons, so the old comparison and value are dropped. */
  protected setField(field: string): void {
    this.set({ field, operator: operatorsFor(field)[0].value, value: '' });
  }

  protected add(): void {
    this.saved.emit(toRule(this.draft()));
  }
}
