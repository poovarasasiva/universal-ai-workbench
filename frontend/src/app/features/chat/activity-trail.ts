import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { ActivityItem } from '../../core/chat-stream';
import { IconComponent, IconName } from '../../core/ui/icon';
import { BadgeComponent } from '../../core/ui/badge';

/** Which glyph stands for which kind of work. One place, so the trail reads consistently. */
const KIND_ICONS: Record<string, IconName> = {
  model: 'model',
  capability: 'capability',
  retrieval: 'retrieval',
  guardrail: 'guardrail',
  workflow: 'workflows',
};

/**
 * What the platform actually did, step by step.
 *
 * This is the evidence behind an answer, which matters more here than in most products: an answer
 * about business data with no capability call behind it was produced by the model's own
 * recollection, and the two read identically as prose. The trail is how someone tells them apart.
 *
 * Shown open while a turn is running, because that is when it answers "is anything happening?",
 * and collapsed to a summary afterwards, because by then the answer is the point.
 */
@Component({
  selector: 'app-activity-trail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent, BadgeComponent],
  template: `
    <div class="trail" [class.live]="running()">
      @for (item of items(); track item.id) {
        <div class="row" [class.pending]="item.status === 'started'">
          <span class="glyph" [class]="item.kind">
            <app-icon [name]="iconFor(item.kind)" [size]="12" />
          </span>

          <span class="label">{{ item.label }}</span>

          @if (item.detail) {
            <span class="detail">{{ item.detail }}</span>
          }

          <span class="end">
            @if (item.durationMs !== null) {
              <span class="ms">{{ item.durationMs }}ms</span>
            }

            @switch (item.status) {
              @case ('started') {
                <app-icon name="running" [size]="12" class="spin" />
              }
              @case ('succeeded') {
                <app-icon name="check" [size]="12" class="tick" />
              }
              @case ('denied') {
                <app-badge tone="danger">denied</app-badge>
              }
              @case ('skipped') {
                <app-badge tone="warning">waiting</app-badge>
              }
              @default {
                <app-badge tone="danger">failed</app-badge>
              }
            }
          </span>
        </div>
      }
    </div>
  `,
  styles: [
    `
      .trail {
        margin-top: var(--s3);
        padding: var(--s2) var(--s3);
        background: var(--surface-sunken);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius);
      }

      .trail.live {
        border-color: var(--accent-subtle);
      }

      .row {
        display: flex;
        align-items: center;
        gap: var(--s2);
        padding: var(--s1) 0;
        font-size: 12.5px;
        color: var(--text-subtle);
      }

      .glyph {
        display: grid;
        place-items: center;
        width: 20px;
        height: 20px;
        flex: none;
        border-radius: var(--radius-sm);
        background: var(--surface-hover);
        color: var(--text-subtle);
      }

      /* Each kind of work keeps its own colour, so the shape of a turn is legible at a glance:
         a guardrail, then a model, then two capabilities, then the model again. */
      .glyph.capability {
        background: var(--accent-subtle);
        color: var(--accent-text);
      }

      .glyph.retrieval {
        background: var(--discovery-surface);
        color: var(--discovery-text);
      }

      .glyph.guardrail {
        background: var(--success-surface);
        color: var(--success-text);
      }

      .label {
        color: var(--text);
        font-weight: 500;
      }

      .detail,
      .ms {
        color: var(--text-subtlest);
        font-size: 11.5px;
      }

      .detail {
        min-width: 0;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }

      .end {
        display: flex;
        align-items: center;
        gap: var(--s2);
        margin-left: auto;
        flex: none;
      }

      .tick {
        color: var(--success-bold);
      }

      /* A step still in flight is dimmed, so the eye lands on what has settled. */
      .row.pending .label {
        color: var(--text-subtle);
      }
    `,
  ],
})
export class ActivityTrailComponent {
  readonly items = input.required<readonly ActivityItem[]>();
  readonly running = input(false);

  protected iconFor(kind: string): IconName {
    return KIND_ICONS[kind] ?? 'activity';
  }
}
