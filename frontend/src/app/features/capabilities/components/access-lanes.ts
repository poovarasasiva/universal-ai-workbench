import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { CapabilityAccess, CapabilityPolicyRow } from '../../../core/api.types';
import { IconComponent } from '../../../shared/ui/icon';
import { Answer, answerFor, domainOf, titleOf } from '../data/access';

interface Card {
  readonly row: CapabilityPolicyRow;
  readonly answer: Answer;
}

/** One role's world in three columns: what it can do, what waits for a person, what it cannot. */
@Component({
  selector: 'app-access-lanes',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    @for (lane of lanes(); track lane.id) {
      <section [class]="lane.id">
        <header>
          <span class="dot"></span>
          <h2>{{ lane.title }}</h2>
          <span class="total">{{ lane.cards.length }}</span>
        </header>
        @for (card of lane.cards; track card.row.name) {
          <button type="button" class="plain tool rise" [style.--i]="$index" (click)="opened.emit(card.row.name)">
            <span class="glyph"><app-icon [name]="domain(card.row).icon" [size]="15" /></span>
            <span class="text">
              <span class="title">{{ title(card.row.name) }}</span>
              <span class="reason">{{ card.answer.reason }}</span>
            </span>
            @if (card.row.ruleCount > 0) {
              <span class="chip" [attr.title]="card.row.ruleCount + ' extra rules'">
                <app-icon name="guardrail" [size]="11" /> {{ card.row.ruleCount }}
              </span>
            }
            <app-icon name="chevronRight" [size]="14" class="go" />
          </button>
        } @empty {
          <p class="none">{{ lane.empty }}</p>
        }
      </section>
    }
  `,
  styles: `
    :host { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: var(--s4); align-items: start; }
    section { --tone: var(--success-bold); display: flex; flex-direction: column; gap: var(--s2); padding: var(--s3); border: 1px solid var(--border-subtle); border-radius: var(--radius-lg); background: linear-gradient(color-mix(in srgb, var(--tone) 9%, transparent), transparent 90px), var(--surface-sunken); }
    section.approval { --tone: var(--warning-bold); }
    section.cannot { --tone: var(--text-subtlest); }
    header { display: flex; align-items: center; gap: var(--s2); padding: 2px var(--s1) var(--s1); }
    h2 { margin: 0; font-size: 13.5px; }
    .dot { width: 8px; height: 8px; border-radius: 50%; background: var(--tone); box-shadow: 0 0 10px var(--tone); }
    .total { margin-left: auto; color: var(--text-subtlest); font: 700 13px var(--font-mono); }
    .tool { display: flex; align-items: center; gap: var(--s3); padding: 9px 10px !important; border: 1px solid var(--border); border-radius: var(--radius); background: var(--surface-raised) !important; text-align: left; transition: transform var(--fast) var(--ease), border-color var(--fast); }
    .tool:hover { border-color: var(--tone); transform: translateX(3px); }
    .glyph { display: grid; place-items: center; flex: none; width: 30px; height: 30px; border-radius: var(--radius-sm); background: color-mix(in srgb, var(--tone) 14%, transparent); color: var(--tone); }
    .text { display: flex; flex: 1; flex-direction: column; min-width: 0; }
    .title { color: var(--text); font-size: 13px; font-weight: 600; }
    .reason { overflow: hidden; color: var(--text-subtlest); font-size: 11.5px; font-weight: 400; text-overflow: ellipsis; white-space: nowrap; }
    .cannot .title { color: var(--text-subtle); }
    .chip { display: inline-flex; align-items: center; gap: 3px; color: var(--accent-text); font-size: 11px; }
    .go { color: var(--text-subtlest); }
    .none { margin: 0; padding: var(--s4) var(--s2); color: var(--text-subtlest); font-size: 12.5px; text-align: center; }
    @media (max-width: 900px) { :host { grid-template-columns: 1fr; } }
  `,
})
export class AccessLanes {
  readonly rows = input.required<readonly CapabilityPolicyRow[]>();
  readonly access = input.required<CapabilityAccess>();
  readonly role = input.required<string>();
  readonly opened = output<string>();

  protected readonly title = titleOf;
  protected readonly domain = domainOf;

  protected readonly lanes = computed(() => {
    const cards: Card[] = this.rows().map((row) => ({ row, answer: answerFor(row, this.role(), this.access()) }));
    const of = (...verdicts: string[]) => cards.filter((card) => verdicts.includes(card.answer.verdict));

    return [
      { id: 'can', title: 'Can do', cards: of('can'), empty: 'Nothing runs without a check.' },
      { id: 'approval', title: 'Needs approval', cards: of('approval'), empty: 'Nothing waits for approval.' },
      { id: 'cannot', title: 'Cannot do', cards: of('missing', 'blocked', 'off'), empty: 'Nothing is out of reach.' },
    ];
  });
}
