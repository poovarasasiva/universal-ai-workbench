import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { IconComponent } from '../../../../shared/ui/icon';
import { AgentChoice } from '../agent-picker/agent-picker';
import { ToolTags } from '../tool-tags/tool-tags';

/**
 * The chosen agent: what it solves, then whatever is projected in (the goal box, which must stay
 * visible), then the details as sections that open and close.
 */
@Component({
  selector: 'app-agent-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, ToolTags],
  template: `
    @let agent = choice();
    <h2>{{ agent.title }}</h2>
    <p class="solves">{{ agent.solves }}</p>

    <ng-content />

    <details>
      <summary><app-icon name="chevronRight" [size]="14" /> How it works</summary>
      <ol class="how">
        @for (line of agent.how; track line) {
          <li>{{ line }}</li>
        }
      </ol>
    </details>

    <details>
      <summary><app-icon name="chevronRight" [size]="14" /> Example input and output</summary>
      <div class="example">
        <div><span class="label">Input</span>{{ agent.example.input }}</div>
        <app-icon name="arrowRight" [size]="14" class="arrow" />
        <div><span class="label">Output</span>{{ agent.example.output }}</div>
      </div>
    </details>

    <details open>
      <summary>
        <app-icon name="chevronRight" [size]="14" /> Tools
        @if (agent.approval) {
          <span class="approval"><app-icon name="approvals" [size]="12" /> May need approval</span>
        }
      </summary>
      @if (agent.tools.length > 0) {
        <app-tool-tags [tools]="agent.tools" />
      } @else {
        <span class="dim">{{ agent.name ? 'None, it only uses the model' : 'Those of the agent it picks' }}</span>
      }
    </details>
  `,
  styles: `
    :host { display: block; }
    h2 { margin: 0 0 var(--s1); }
    .solves { margin: 0 0 var(--s4); color: var(--text-subtle); }

    details { margin-top: var(--s3); padding-top: var(--s3); border-top: 1px solid var(--border-subtle); }
    summary { display: flex; align-items: center; gap: var(--s2); cursor: pointer; list-style: none; font-size: 13px; font-weight: 600; }
    summary::-webkit-details-marker { display: none; }
    summary > app-icon { color: var(--text-subtlest); transition: transform var(--fast); }
    details[open] > summary > app-icon { transform: rotate(90deg); }
    details > :not(summary) { margin-top: var(--s3); }

    .how { margin-bottom: 0; padding-left: 20px; color: var(--text-subtle); font-size: 12.5px; }
    .how li + li { margin-top: 4px; }
    .how li::marker { color: var(--accent-text); font-weight: 700; }

    .example {
      display: grid;
      grid-template-columns: 1fr auto 1fr;
      align-items: center;
      gap: var(--s3);
      padding: var(--s3);
      border: 1px dashed var(--border-strong);
      border-radius: var(--radius);
      background: var(--surface-sunken);
      font-size: 12.5px;
    }

    .label { display: block; color: var(--text-subtlest); font-size: 11px; font-weight: 700; }
    .arrow { color: var(--text-subtlest); }
    .approval { display: inline-flex; align-items: center; gap: 4px; margin-left: auto; color: var(--warning-text); font-size: 12px; }

    @media (max-width: 560px) {
      .example { grid-template-columns: 1fr; }
      .arrow { display: none; }
    }
  `,
})
export class AgentDetail {
  readonly choice = input.required<AgentChoice>();
}
