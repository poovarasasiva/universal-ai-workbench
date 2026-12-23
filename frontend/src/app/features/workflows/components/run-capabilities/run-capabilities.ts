import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { BadgeComponent, BadgeTone } from '../../../../shared/ui/badge';
import { CapabilityCall, TraceState } from '../../data/run-trace';
import { ToolTags } from '../tool-tags/tool-tags';

const TONES: Record<string, BadgeTone> = {
  succeeded: 'success',
  denied: 'danger',
  approval_required: 'warning',
};

/** The tool calls of a run: what each is for and, when traced, what went in and came back. */
@Component({
  selector: 'app-run-capabilities',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [BadgeComponent, ToolTags],
  template: `
    @for (call of calls(); track $index) {
      <div class="call">
        <div class="head">
          <app-tool-tags [tools]="[call.tool]" />
          <span class="dim">{{ call.risk }}</span>
          <app-badge [tone]="tones[call.result] ?? 'neutral'">{{ call.result }}</app-badge>
        </div>
        @if (call.purpose) {
          <p><span class="label">Why</span>{{ call.purpose }}</p>
        }
        @if (call.input) {
          <p><span class="label">Input</span><code>{{ call.input }}</code></p>
        }
        @if (call.output) {
          <p><span class="label">Output</span><code>{{ call.output }}</code></p>
        }
      </div>
    }

    @if (trace() === 'off') {
      <p class="note">Inputs and outputs are not recorded here. Set Trace__Enabled=true on the API to capture them.</p>
    } @else if (trace() === 'unavailable') {
      <p class="note">Inputs and outputs are visible to administrators only.</p>
    }
  `,
  styles: `
    :host { display: block; }
    .call { padding: var(--s3) 0; }
    .call:first-child { padding-top: 0; }
    .call + .call { border-top: 1px solid var(--border-subtle); }
    .head { display: flex; align-items: center; gap: var(--s3); }
    .head app-tool-tags { flex: 1; min-width: 0; }
    p { display: flex; gap: var(--s3); margin: var(--s2) 0 0; font-size: 12.5px; }
    .label { flex: none; width: 46px; color: var(--text-subtlest); font-size: 11px; font-weight: 700; }
    code { min-width: 0; font: 11.5px var(--font-mono); color: var(--text-subtle); overflow-wrap: anywhere; }
    .dim { font-size: 12px; }
    .note { margin-top: var(--s3); color: var(--text-subtlest); }
  `,
})
export class RunCapabilities {
  readonly calls = input.required<readonly CapabilityCall[]>();
  readonly trace = input<TraceState>('ok');
  protected readonly tones = TONES;
}
