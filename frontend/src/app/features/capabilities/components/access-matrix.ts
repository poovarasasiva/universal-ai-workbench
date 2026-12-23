import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { CapabilityAccess, CapabilityPolicyRow } from '../../../core/api.types';
import { IconComponent, IconName } from '../../../shared/ui/icon';
import { Verdict, answerFor, domainOf, isAdjustable, titleOf } from '../data/access';

const GLYPHS: Record<Verdict, IconName> = {
  can: 'check',
  approval: 'approvals',
  blocked: 'denied',
  missing: 'lock',
  off: 'close',
};

/** Every capability against every role. Administrators click a cell to remove or restore a role. */
@Component({
  selector: 'app-access-matrix',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [IconComponent],
  template: `
    <table>
      <thead>
        <tr>
          <th>Tool</th>
          @for (role of access().roles; track role) {
            <th class="cell" [class.lit]="role === lens()">{{ role }}</th>
          }
        </tr>
      </thead>
      @for (group of groups(); track group.label) {
        <tbody>
          <tr class="group">
            <th [attr.colspan]="access().roles.length + 1">{{ group.label }}</th>
          </tr>
          @for (line of group.lines; track line.row.name) {
            <tr>
              <th scope="row">
                <button type="button" class="plain name" (click)="opened.emit(line.row.name)">{{ title(line.row.name) }}</button>
              </th>
              @for (cell of line.cells; track cell.role) {
                <td class="cell" [class.lit]="cell.role === lens()">
                  <button
                    type="button"
                    class="plain mark"
                    [class]="cell.verdict"
                    [disabled]="!cell.editable || saving() === line.row.name"
                    [attr.title]="cell.hint"
                    [attr.aria-label]="cell.role + ', ' + title(line.row.name) + ': ' + cell.hint"
                    (click)="toggled.emit({ name: line.row.name, role: cell.role })"
                  >
                    <app-icon [name]="cell.glyph" [size]="13" />
                  </button>
                </td>
              }
            </tr>
          }
        </tbody>
      }
    </table>
    <ul class="legend">
      <li><span class="mark can"><app-icon name="check" [size]="12" /></span> Can do</li>
      <li><span class="mark approval"><app-icon name="approvals" [size]="12" /></span> Needs approval</li>
      <li><span class="mark blocked"><app-icon name="denied" [size]="12" /></span> Removed by an admin</li>
      <li><span class="mark missing"><app-icon name="lock" [size]="12" /></span> Role does not allow it</li>
      <li><span class="mark off"><app-icon name="close" [size]="12" /></span> Turned off</li>
    </ul>
  `,
  styles: `
    :host { display: block; overflow-x: auto; }
    table { width: 100%; min-width: 620px; border-collapse: collapse; }
    th, td { padding: 4px 10px; border-bottom: 1px solid var(--border-subtle); text-align: left; }
    thead th { color: var(--text-subtle); font-size: 12px; }
    .cell { width: 96px; text-align: center; }
    .lit { background: color-mix(in srgb, var(--accent) 8%, transparent); }
    .group th { padding-top: var(--s4); color: var(--text-subtlest); font-size: 11.5px; font-weight: 700; }
    tbody tr:not(.group):hover { background: var(--surface-hover); }
    .name { color: var(--text) !important; font-size: 13px; font-weight: 600; }
    .name:hover { color: var(--accent-text) !important; }
    .mark { display: inline-grid; place-items: center; width: 28px; min-height: 28px !important; height: 28px; padding: 0 !important; border-radius: 8px; border: 1px solid transparent; }
    button.mark:not(:disabled):hover { border-color: currentColor; transform: scale(1.12); }
    button.mark:disabled { opacity: 1; cursor: default; }
    .can { background: var(--success-surface) !important; color: var(--success-text) !important; }
    .approval { background: var(--warning-surface) !important; color: var(--warning-text) !important; }
    .blocked { background: var(--danger-surface) !important; color: var(--danger-text) !important; }
    .missing, .off { color: var(--text-disabled) !important; }
    .legend { display: flex; flex-wrap: wrap; gap: var(--s4); margin: var(--s4) 0 0; padding: 0; color: var(--text-subtle); font-size: 12px; list-style: none; }
    .legend li { display: flex; align-items: center; gap: 6px; }
    .legend .mark { width: 22px; height: 22px; min-height: 22px !important; }
  `,
})
export class AccessMatrix {
  readonly rows = input.required<readonly CapabilityPolicyRow[]>();
  readonly access = input.required<CapabilityAccess>();
  readonly lens = input('');
  readonly saving = input<string | null>(null);
  readonly opened = output<string>();
  readonly toggled = output<{ name: string; role: string }>();

  protected readonly title = titleOf;

  protected readonly groups = computed(() => {
    const access = this.access();
    const groups = new Map<string, { row: CapabilityPolicyRow; cells: ReturnType<AccessMatrix['cell']>[] }[]>();

    for (const row of this.rows()) {
      const label = domainOf(row).label;
      const lines = groups.get(label) ?? [];
      lines.push({ row, cells: access.roles.map((role) => this.cell(row, role)) });
      groups.set(label, lines);
    }

    return [...groups].map(([label, lines]) => ({ label, lines }));
  });

  private cell(row: CapabilityPolicyRow, role: string) {
    const answer = answerFor(row, role, this.access());
    const editable = this.access().canEdit && isAdjustable(answer, role);
    const action = answer.verdict === 'blocked' ? 'click to allow' : 'click to remove';

    return {
      role,
      editable,
      verdict: answer.verdict,
      glyph: GLYPHS[answer.verdict],
      hint: editable ? `${answer.reason} — ${action}` : answer.reason,
    };
  }
}
