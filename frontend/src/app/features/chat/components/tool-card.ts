import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { IconComponent } from '../../../shared/ui/icon';
import { TraceRecord, fieldsOf } from '../data/answer-details';

/** One capability call: what it is for, what it was given and what came back. */
@Component({
  selector: 'app-tool-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <header>
      <app-icon name="capability" [size]="14" />
      <span class="name">{{ name() }}</span>
      <span class="status" [class.bad]="status() !== 'succeeded'">{{ status() }}</span>
      @if (trace(); as record) {
        <span class="time">{{ record.durationMs }}ms</span>
      }
    </header>

    @if (purpose()) {
      <p class="why"><strong>Why this tool</strong> {{ purpose() }}</p>
    }

    @if (trace()) {
      <div class="io">
        @for (side of sides(); track side.label) {
          <section>
            <h4>{{ side.label }}</h4>
            <dl>
              @for (field of side.fields; track $index) {
                <div>
                  @if (field.key) {
                    <dt>{{ field.key }}</dt>
                  }
                  <dd>{{ field.value }}</dd>
                </div>
              } @empty {
                <dd class="none">None recorded</dd>
              }
            </dl>
          </section>
        }
      </div>
    }
  `,
  styles: `
    :host { display: block; padding: var(--s3); border: 1px solid var(--border); border-radius: var(--radius); background: var(--surface-raised); }
    header { display: flex; align-items: center; gap: var(--s2); }
    header app-icon { color: var(--accent-text); }
    .name { font: 600 12.5px var(--font-mono); }
    .status { color: var(--success-text); font-size: 11.5px; font-weight: 600; }
    .status.bad { color: var(--warning-text); }
    .time { margin-left: auto; color: var(--text-subtlest); font: 11px var(--font-mono); }
    .why { margin: var(--s2) 0 0; color: var(--text-subtle); font-size: 12.5px; }
    .why strong { margin-right: 4px; color: var(--text); }
    .io { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 220px), 1fr)); gap: var(--s2); margin-top: var(--s3); }
    section { min-width: 0; padding: var(--s2) var(--s3); border-radius: var(--radius); background: var(--surface-hover); }
    h4 { margin: 0 0 4px; color: var(--text-subtlest); font-size: 11.5px; }
    dl { margin: 0; font-size: 12px; }
    dl > div { display: flex; gap: var(--s2); }
    dt { flex: none; color: var(--text-subtlest); }
    dd { margin: 0; min-width: 0; overflow-wrap: anywhere; }
    .none { color: var(--text-subtlest); }
  `,
})
export class ToolCard {
  readonly name = input.required<string>();
  readonly status = input('succeeded');
  readonly purpose = input('');
  readonly trace = input<TraceRecord>();

  protected readonly sides = computed(() => [
    { label: 'Input', fields: fieldsOf(this.trace()?.input ?? null) },
    { label: 'Output', fields: fieldsOf(this.trace()?.output ?? null) },
  ]);
}
