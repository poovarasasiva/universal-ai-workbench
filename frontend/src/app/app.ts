import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { clearChunkRecoveryMarker, recoverFromStaleChunks } from './core/chunk-recovery';
import { Motion } from './core/motion';
import { Session } from './core/session';
import { Sidebar } from './layout/sidebar/sidebar';
import { SidebarState } from './layout/sidebar/sidebar-state';
import { Topbar } from './layout/topbar/topbar';
import { OfflineScreen } from './layout/offline/offline-screen';

/** Application shell: top bar, collapsible sidebar and one scrolling content column. */
@Component({
  selector: 'app-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterOutlet, Topbar, Sidebar, OfflineScreen],
  template: `
    <app-offline-screen />
    @if (session.isSignedIn()) {
      <app-topbar />
      <app-sidebar />
      <main class="content" [class.wide]="sidebar.expanded()">
        <router-outlet />
      </main>
    } @else {
      <router-outlet />
    }
  `,
  styles: `
    :host { display: block; height: 100%; }

    main {
      height: 100%;
      margin-left: var(--rail-width);
      padding: calc(var(--topbar-height) + var(--s5)) var(--s8) var(--s6);
      overflow-y: auto;
      overscroll-behavior: contain;
      view-transition-name: page;
      transition: margin-left var(--medium) var(--ease);
    }

    main.wide { margin-left: var(--nav-width); }

    @media (max-width: 640px) {
      main, main.wide {
        margin-left: 56px;
        padding-inline: var(--s3);
      }
    }
  `,
})
export class App {
  protected readonly session = inject(Session);
  protected readonly sidebar = inject(SidebarState);
  /** Constructed here so the motion choice applies before the first screen. */
  protected readonly motion = inject(Motion);

  constructor() {
    // Screens are lazy-loaded, so a redeploy under an open tab can leave a stale chunk name.
    recoverFromStaleChunks();

    inject(Router)
      .events.pipe(
        filter((event) => event instanceof NavigationEnd),
        takeUntilDestroyed(),
      )
      .subscribe(() => clearChunkRecoveryMarker());
  }
}
