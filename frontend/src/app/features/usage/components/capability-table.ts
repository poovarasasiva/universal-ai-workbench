import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { AuditEntry } from '../../../core/api.types';
import { ago, capabilityStats } from '../data/activity';

/** How each capability has been doing: calls, success rate, refusals and when it last ran. */
@Component({
  selector: 'app-capability-table',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h3>Capabilities</h3>
    <div class="scroll">
      <table>
        <thead>
          <tr>
            <th>Capability</th>
            <th class="num">Calls</th>
            <th class="num">Success</th>
            <th class="num">Denied</th>
            <th class="num">Last used</th>
          </tr>
        </thead>
        <tbody>
          @for (row of rows(); track row.tool) {
            <tr>
              <td class="name">{{ row.tool }}</td>
              <td class="num">{{ row.calls }}</td>
              <td class="num">{{ percent(row.successRate) }}</td>
              <td class="num" [class.bad]="row.denied">{{ row.denied }}</td>
              <td class="num">{{ ago(row.lastUsed, now()) }}</td>
            </tr>
          } @empty {
            <tr><td colspan="5">No capability was called in this window.</td></tr>
          }
        </tbody>
      </table>
    </div>
  `,
  styleUrl: './data-table.css',
})
export class CapabilityTable {
  readonly entries = input.required<readonly AuditEntry[]>();
  readonly now = input.required<number>();

  protected readonly rows = computed(() => capabilityStats(this.entries()));
  protected readonly ago = ago;
  protected readonly percent = (share: number) => `${Math.round(share * 100)}%`;
}
