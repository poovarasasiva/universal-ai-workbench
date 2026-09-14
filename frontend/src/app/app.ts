import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { filter } from 'rxjs';
import { Session } from './core/session';
import { clearChunkRecoveryMarker, recoverFromStaleChunks } from './core/chunk-recovery';
import { IconComponent } from './core/ui/icon';
import { BrandMarkComponent } from './layout/brand';
import { ThemeToggleComponent } from './layout/theme-toggle';
import { NAVIGATION } from './layout/navigation';
import { environment } from '../environments/environment';

/**
 * Application shell: a fixed product bar, a fixed left navigation, and a scrolling content column.
 *
 * Layout and nothing else. It used to carry the sign-in form too, which meant the component every
 * screen depends on also owned form validation and an authentication error path - so a change to
 * either was a change inside the file everyone else was working in. Sign-in is now its own route.
 *
 * The arrangement follows Confluence: the bar carries identity and never moves, navigation is a
 * column of grouped links with a clear selected state, content scrolls beneath both. A dull
 * arrangement, which is the point - a tool people use all day should put everything in the same
 * place every time.
 */
@Component({
  selector: 'app-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    IconComponent,
    BrandMarkComponent,
    ThemeToggleComponent,
  ],
  template: `
    @if (session.isSignedIn()) {
      <div class="shell">
        <header class="topbar">
          <a class="brand" routerLink="/chat">
            <app-brand-mark [size]="26" />
            <span class="name">AI Workbench</span>
          </a>

          <span class="divider"></span>
          <span class="tagline">Agentic AI Platform</span>

          <span class="spacer"></span>

          <app-theme-toggle />

          <div class="who">
            <span class="avatar" aria-hidden="true">{{ initial() }}</span>
            <span class="identity">
              <span class="user">{{ session.current()?.userId }}</span>
              <span class="role">{{ session.current()?.roles?.join(', ') }}</span>
            </span>
            <span class="tenant">{{ session.current()?.tenantId }}</span>
          </div>
        </header>

        <aside class="sidebar">
          @for (section of navigation; track section.label) {
            <div class="nav-section">
              <div class="nav-label">{{ section.label }}</div>
              <nav class="nav">
                @for (item of section.items; track item.path) {
                  <a [routerLink]="item.path" routerLinkActive="active">
                    <app-icon [name]="item.icon" [size]="16" />
                    <span>{{ item.label }}</span>
                  </a>
                }
              </nav>
            </div>
          }

          <div class="nav-foot">
            <!--
              Help, above the session card and always visible.

              Answering "where is the documentation?" should take one click from anywhere in the
              application, which means the link cannot live on a page somebody has to find first.
              The API reference is beside it because the two answer different questions: one is
              how the system works, the other is how to call it.
            -->
            <div class="help">
              <a [href]="docsUrl" target="_blank" rel="noopener">
                <app-icon name="knowledge" [size]="14" />
                <span>Documentation</span>
                <app-icon name="chevronRight" [size]="13" class="go" />
              </a>

              <a [href]="apiReferenceUrl" target="_blank" rel="noopener">
                <app-icon name="capability" [size]="14" />
                <span>API reference</span>
                <app-icon name="chevronRight" [size]="13" class="go" />
              </a>
            </div>

            <div class="session-card">
              <div class="session-head">
                <app-icon name="guardrail" [size]="13" />
                <span>{{ session.permissions().length }} permissions</span>
              </div>
              <button class="secondary small" (click)="session.signOut()">
                <app-icon name="logout" [size]="13" />
                Sign out
              </button>
            </div>
          </div>
        </aside>

        <main class="content">
          <router-outlet />
        </main>
      </div>
    } @else {
      <router-outlet />
    }
  `,
  styles: [
    `
      /* ---- Product bar ---- */

      .brand {
        display: flex;
        align-items: center;
        gap: var(--s2);
        color: var(--text);
        font-size: 15px;
        font-weight: 600;
        letter-spacing: -0.006em;
        text-decoration: none;
      }

      .brand:hover {
        text-decoration: none;
      }

      .divider {
        width: 1px;
        height: 20px;
        background: var(--border);
      }

      .tagline {
        color: var(--text-subtlest);
        font-size: 12.5px;
        font-weight: 500;
      }

      @media (max-width: 720px) {
        .divider,
        .tagline {
          display: none;
        }
      }

      .spacer {
        flex: 1;
      }

      /* ---- Identity ---- */

      .who {
        display: flex;
        align-items: center;
        gap: var(--s2);
        padding-left: var(--s3);
        border-left: 1px solid var(--border);
      }

      .avatar {
        display: grid;
        place-items: center;
        width: 26px;
        height: 26px;
        border-radius: 50%;
        background: var(--accent);
        color: var(--on-accent);
        font-size: 12px;
        font-weight: 700;
        text-transform: uppercase;
      }

      .identity {
        display: flex;
        flex-direction: column;
        line-height: 1.25;
      }

      .identity .user {
        color: var(--text);
        font-size: 13px;
        font-weight: 600;
      }

      .identity .role {
        color: var(--text-subtlest);
        font-size: 11px;
      }

      .tenant {
        padding: 2px var(--s2);
        border-radius: var(--radius-sm);
        background: var(--accent-subtle);
        color: var(--text-selected);
        font-size: 11px;
        font-weight: 700;
        letter-spacing: 0.03em;
        text-transform: uppercase;
      }

      @media (max-width: 560px) {
        .identity {
          display: none;
        }
      }

      /* ---- Help links ---- */

      .help {
        display: flex;
        flex-direction: column;
        gap: 2px;
        margin-bottom: var(--s3);
      }

      .help a {
        display: flex;
        align-items: center;
        gap: var(--s3);
        padding: var(--s2) var(--s3);
        border-radius: var(--radius);
        color: var(--text-subtle);
        font-size: 13px;
        font-weight: 500;
        text-decoration: none;
        transition:
          background-color var(--fast) var(--ease),
          color var(--fast) var(--ease);
      }

      .help a:hover {
        background: var(--surface-hover);
        color: var(--text);
        text-decoration: none;
      }

      .help .go {
        margin-left: auto;
        opacity: 0;
        transition:
          opacity var(--fast) var(--ease),
          transform var(--fast) var(--ease);
      }

      .help a:hover .go {
        opacity: 1;
        transform: translateX(2px);
      }

      /* ---- Sidebar footer ---- */

      .session-card {
        display: flex;
        flex-direction: column;
        gap: var(--s2);
        padding: var(--s3);
        background: var(--surface-sunken);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius);
      }

      .session-head {
        display: flex;
        align-items: center;
        gap: var(--s2);
        color: var(--text-subtle);
        font-size: 12px;
        font-weight: 500;
      }
    `,
  ],
})
export class App {
  protected readonly session = inject(Session);
  protected readonly navigation = NAVIGATION;

  /** The documentation site. Configured per environment - see src/environments. */
  protected readonly docsUrl = environment.docsUrl;

  /**
   * The interactive API reference, served by the API itself in Development.
   *
   * Built from apiBase rather than hardcoded, so it is correct both behind the dev proxy - where
   * apiBase is empty and this resolves against the current origin - and in a deployment where the
   * API is on another host.
   */
  protected readonly apiReferenceUrl = `${environment.apiBase}/scalar/v1`;

  constructor() {
    // Every screen is lazy-loaded, so a redeploy - or the dev server rebuilding under an open tab
    // - can leave this application asking for a chunk filename that no longer exists. See
    // chunk-recovery.ts for why the answer is a reload rather than a retry.
    recoverFromStaleChunks();

    inject(Router)
      .events.pipe(
        filter((event) => event instanceof NavigationEnd),
        takeUntilDestroyed(),
      )
      .subscribe(() => clearChunkRecoveryMarker());
  }

  protected initial(): string {
    return this.session.current()?.userId?.charAt(0) ?? '?';
  }
}
