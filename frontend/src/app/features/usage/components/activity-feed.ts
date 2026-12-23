import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { AuditEntry } from '../../../core/api.types';
import { ago, outcomeOf } from '../data/activity';

/** The latest audit entries, newest first. */
@Component({
  selector: 'app-activity-feed',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h3>Recent activity</h3>
    <div class="scroll">
      <table>
        <thead>
          <tr>
            <th>What</th>
            <th>Who</th>
            <th>Outcome</th>
            <th class="num">When</th>
          </tr>
        </thead>
        <tbody>
          @for (entry of latest(); track $index) {
            <tr>
              <td class="name">{{ entry.tool ?? entry.action }}</td>
              <td>{{ entry.userId }}</td>
              <td><i [class]="outcomeOf(entry.result)"></i>{{ entry.result.replace('_', ' ') }}</td>
              <td class="num">{{ ago(entry.timestampUtc, now()) }}</td>
            </tr>
          } @empty {
            <tr><td colspan="4">Nothing happened in this window.</td></tr>
          }
        </tbody>
      </table>
    </div>
  `,
  styleUrl: './data-table.css',
})
export class ActivityFeed {
  readonly entries = input.required<readonly AuditEntry[]>();
  readonly now = input.required<number>();

  protected readonly latest = computed(() =>
    [...this.entries()]
      .sort((a, b) => Date.parse(b.timestampUtc) - Date.parse(a.timestampUtc))
      .slice(0, 30),
  );
  protected readonly ago = ago;
  protected readonly outcomeOf = outcomeOf;
}
