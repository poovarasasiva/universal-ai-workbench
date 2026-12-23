import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { environment } from '../../../environments/environment';
import { IconComponent } from '../../shared/ui/icon';
import { TooltipDirective } from '../../shared/ui/tooltip/tooltip.directive';
import { BrandMarkComponent } from '../brand/brand-mark';
import { ProfileMenu } from '../profile-menu/profile-menu';
import { ThemeToggleComponent } from '../theme-switch/theme-switch';

@Component({
  selector: 'app-topbar',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    IconComponent,
    TooltipDirective,
    BrandMarkComponent,
    ProfileMenu,
    ThemeToggleComponent,
  ],
  template: `
    <a class="brand" routerLink="/chat">
      <app-brand-mark [size]="34" />
      <span class="words">
        <span class="name">AI Workbench</span>
        <span class="tagline">Agentic AI Platform</span>
      </span>
    </a>

    <span class="spacer"></span>

    <a class="link" [href]="docsUrl" target="_blank" rel="noopener" appTooltip="Documentation" tooltipSide="bottom" aria-label="Documentation">
      <app-icon name="knowledge" [size]="17" />
    </a>
    <a class="link" [href]="apiReferenceUrl" target="_blank" rel="noopener" appTooltip="API reference" tooltipSide="bottom" aria-label="API reference">
      <app-icon name="code" [size]="17" />
    </a>

    <app-theme-toggle />
    <app-profile-menu />
  `,
  styleUrl: './topbar.css',
})
export class Topbar {
  protected readonly docsUrl = environment.docsUrl;
  protected readonly apiReferenceUrl = `${environment.apiBase}/scalar/v1`;
}
