import { ChangeDetectionStrategy, Component, input, model } from '@angular/core';

export interface RoleSummary {
  readonly role: string;
  readonly can: number;
  readonly approval: number;
  readonly cannot: number;
}

/** "See it as": pick a role and the whole page answers for that person. */
@Component({
  selector: 'app-role-lens',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="lens" role="radiogroup" aria-label="See capabilities as a role">
      @for (item of summaries(); track item.role) {
        @let total = item.can + item.approval + item.cannot || 1;
        <button
          type="button"
          role="radio"
          class="plain role"
          [attr.data-role]="item.role"
          [class.picked]="role() === item.role"
          [attr.aria-checked]="role() === item.role"
          (click)="role.set(item.role)"
        >
          <span class="who">
            <strong>{{ item.role }}</strong>
            @if (mine().includes(item.role)) {
              <span class="you">You</span>
            }
          </span>
          <span class="count"><b>{{ item.can + item.approval }}</b> of {{ total }} tools</span>
          <span class="meter" aria-hidden="true">
            <i class="can" [style.flex-grow]="item.can"></i>
            <i class="approval" [style.flex-grow]="item.approval"></i>
            <i class="cannot" [style.flex-grow]="item.cannot"></i>
          </span>
        </button>
      }
    </div>
  `,
  styles: `
    :host { display: block; }
    .lens { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: var(--s3); }
    .role {
      --tone: var(--accent);
      display: flex;
      flex-direction: column;
      align-items: stretch;
      gap: 6px;
      padding: var(--s3) var(--s4) !important;
      border: 1px solid var(--border);
      border-radius: var(--radius-lg);
      background: var(--surface-raised) !important;
      text-align: left;
      transition: transform var(--fast) var(--ease), border-color var(--fast), box-shadow var(--fast);
    }
    .role[data-role='Admin'] { --tone: var(--discovery-text); }
    .role[data-role='Analyst'] { --tone: var(--info-text); }
    .role[data-role='Support'] { --tone: var(--success-text); }
    .role[data-role='Viewer'] { --tone: var(--warning-text); }
    .role:hover { transform: translateY(-2px); }
    .role.picked {
      border-color: var(--tone);
      background: color-mix(in srgb, var(--tone) 10%, var(--surface-raised)) !important;
      box-shadow: 0 0 0 1px var(--tone), 0 10px 28px -14px var(--tone);
    }
    .who { display: flex; align-items: center; justify-content: space-between; color: var(--tone); }
    .you { padding: 0 6px; border-radius: var(--radius-pill); background: var(--surface-pressed); color: var(--text); font-size: 10.5px; font-weight: 700; }
    .count { color: var(--text-subtlest); font-size: 12px; font-weight: 400; }
    .count b { color: var(--text); font-size: 20px; }
    .meter { display: flex; gap: 2px; height: 5px; overflow: hidden; border-radius: var(--radius-pill); }
    .meter i { flex-basis: 0; transition: flex-grow var(--slow) var(--ease); }
    .can { background: var(--success-bold); }
    .approval { background: var(--warning-bold); }
    .cannot { background: var(--border-strong); }
  `,
})
export class RoleLens {
  readonly summaries = input.required<readonly RoleSummary[]>();
  readonly mine = input<readonly string[]>([]);
  readonly role = model.required<string>();
}
