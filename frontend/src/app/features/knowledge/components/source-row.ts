import { ChangeDetectionStrategy, Component, computed, input, model, signal } from '@angular/core';
import { Citation } from '../../../core/api.types';
import { Collapse } from '../../../shared/ui/collapse';
import { IconComponent } from '../../../shared/ui/icon';
import { matchPassage } from '../data/highlight';
import { FileBadge } from './file-badge';

/** One source: title and version; the whole row opens the sentence that matters. */
@Component({
  selector: 'app-source-row',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Collapse, IconComponent, FileBadge],
  template: `
    <button type="button" class="plain head" [attr.aria-expanded]="open()" (click)="open.set(!open())">
      @if (cited()) {
        <span class="index">{{ source().index }}</span>
      }
      <app-file-badge [name]="source().documentName" />
      <span class="name">{{ source().documentName }}</span>
      <span class="version">v{{ source().documentVersion }}</span>
      <app-icon name="chevronRight" [size]="15" class="chevron" />
    </button>

    <app-collapse [open]="open()">
      @let found = match();
      <div class="body">
        <p>
          @for (part of full() ? found.passage : found.snippet; track $index) {
            @if (part.hit) {
              <mark>{{ part.text }}</mark>
            } @else {
              {{ part.text }}
            }
            @if (full()) {
              {{ ' ' }}
            }
          }
        </p>
        <div class="where">
          <app-icon name="retrieval" [size]="12" />
          <span>
            {{ source().documentName }} · version {{ source().documentVersion }} · retrieved
            passage {{ source().index }}
            @if (found.sentence > 0) {
              · sentence {{ found.sentence }} of {{ found.sentences }}
            }
          </span>
          @if (found.sentences > 1) {
            <button type="button" class="plain more" (click)="full.set(!full())">
              {{ full() ? 'Show less' : 'Full passage' }}
            </button>
          }
        </div>
      </div>
    </app-collapse>
  `,
  styles: `
    :host {
      display: block;
      border: 1px solid var(--border);
      border-radius: var(--radius);
      background: var(--surface-sunken);
      overflow: hidden;
    }
    .head {
      display: flex;
      align-items: center;
      gap: var(--s2);
      width: 100%;
      padding: 6px var(--s3);
      text-align: left;
    }
    app-file-badge {
      width: 28px;
      height: 30px;
      font-size: 9px;
    }
    .index {
      display: grid;
      place-items: center;
      min-width: 20px;
      height: 20px;
      border-radius: 6px;
      background: var(--accent);
      color: var(--on-accent);
      font-size: 11px;
    }
    .name {
      flex: 1;
      min-width: 0;
      overflow: hidden;
      font-weight: 600;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .version {
      color: var(--text-subtlest);
      font-size: 12px;
    }
    .head:hover:not(:disabled) {
      background: var(--surface-hover);
    }
    .chevron {
      color: var(--text-subtlest);
      transition: transform var(--medium) var(--ease);
    }
    .head[aria-expanded='true'] .chevron {
      transform: rotate(90deg);
    }
    .body {
      padding: 0 var(--s3) var(--s3);
    }
    p {
      margin: 0 0 var(--s2);
      color: var(--text-subtle);
      font-size: 13px;
      line-height: 1.6;
    }
    mark {
      padding: 0 2px;
      border-radius: 4px;
      background: color-mix(in srgb, var(--warning-bold) 28%, transparent);
      color: var(--text);
    }
    .where {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 6px;
      color: var(--text-subtlest);
      font-size: 11.5px;
    }
    .more {
      margin-left: auto;
      color: var(--accent-text);
      font-size: 11.5px;
      font-weight: 600;
    }
  `,
})
export class SourceRow {
  readonly source = input.required<Citation>();
  readonly cited = input(true);
  /** The question and answer, used to find the sentence to highlight. */
  readonly context = input('');
  readonly open = model(false);

  protected readonly full = signal(false);
  protected readonly match = computed(() => matchPassage(this.source().excerpt, this.context()));
}
