import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { IconComponent } from '../../shared/ui/icon';
import { TooltipDirective } from '../../shared/ui/tooltip/tooltip.directive';
import { NAVIGATION } from '../navigation';
import { SidebarState } from './sidebar-state';

@Component({
  selector: 'app-sidebar',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, RouterLinkActive, IconComponent, TooltipDirective],
  host: { '[class.expanded]': 'state.expanded()' },
  template: `
    <nav aria-label="Main">
      @for (section of navigation; track section.label) {
        <div class="group">
          <div class="label" aria-hidden="true">{{ section.label }}</div>
          @for (item of section.items; track item.path) {
            <a
              [routerLink]="item.path"
              routerLinkActive="active"
              ariaCurrentWhenActive="page"
              [attr.aria-label]="item.label"
              [appTooltip]="state.expanded() ? '' : item.label"
              tooltipSide="right"
            >
              <app-icon [name]="item.icon" [size]="17" />
              <span class="text">{{ item.label }}</span>
            </a>
          }
        </div>
      }
    </nav>

    <button
      type="button"
      class="plain toggle"
      [attr.aria-expanded]="state.expanded()"
      [attr.aria-label]="state.expanded() ? 'Collapse sidebar' : 'Expand sidebar'"
      [appTooltip]="state.expanded() ? '' : 'Expand sidebar'"
      tooltipSide="right"
      (click)="state.toggle()"
    >
      <app-icon [name]="state.expanded() ? 'collapse' : 'expand'" [size]="16" />
      <span class="text">Collapse</span>
    </button>
  `,
  styleUrl: './sidebar.css',
})
export class Sidebar {
  protected readonly state = inject(SidebarState);
  protected readonly navigation = NAVIGATION;
}
