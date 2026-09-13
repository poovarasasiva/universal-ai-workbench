import { Component, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { Session } from './core/session';
import { IconComponent } from './core/icons';

/** One navigation entry. Grouped, because a flat list of five stops being scannable at eight. */
interface NavItem {
  readonly path: string;
  readonly label: string;
  readonly icon: string;
}

/**
 * Application shell: a fixed product bar, a fixed left navigation, and a scrolling content column.
 *
 * The structure follows Confluence. The bar carries identity and never moves; navigation is a
 * column of grouped links with icons and a clear selected state; content scrolls underneath both.
 * It is a dull arrangement, which is the point - a tool people use all day should put everything
 * in the same place every time.
 *
 * The sign-in panel exposes tenant, user and role as plain inputs because that is the most useful
 * thing this UI can offer during development: switching tenant and re-running the same query is
 * how isolation becomes visible rather than merely asserted, and dropping to a weaker role is how
 * the permission model becomes visible.
 */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, FormsModule, IconComponent],
  template: `
    <div class="shell">
      <header class="topbar">
        <a class="brand" routerLink="/chat">
          <span class="mark"><app-icon name="sparkle" [size]="15" /></span>
          AI Workbench
        </a>
        <span class="tagline">Agentic AI Platform</span>

        <span class="spacer"></span>

        @if (session.isSignedIn()) {
          <div class="who">
            <app-icon name="user" [size]="14" />
            <span>{{ session.current()?.userId }}</span>
            <span class="tenant">{{ session.current()?.tenantId }}</span>
          </div>
        }
      </header>

      @if (session.isSignedIn()) {
        <aside class="sidebar">
          <div class="nav-section">
            <div class="nav-label">Workspace</div>
            <nav class="nav">
              @for (item of primary; track item.path) {
                <a [routerLink]="item.path" routerLinkActive="active">
                  <app-icon [name]="item.icon" [size]="16" />
                  {{ item.label }}
                </a>
              }
            </nav>
          </div>

          <div class="nav-section">
            <div class="nav-label">Administration</div>
            <nav class="nav">
              @for (item of admin; track item.path) {
                <a [routerLink]="item.path" routerLinkActive="active">
                  <app-icon [name]="item.icon" [size]="16" />
                  {{ item.label }}
                </a>
              }
            </nav>
          </div>

          <div class="nav-foot">
            <div class="session-card">
              <div class="roles">{{ session.current()?.roles?.join(', ') }}</div>
              <div class="perms">{{ session.permissions().length }} permissions</div>
              <button class="secondary small" (click)="session.signOut()">
                <app-icon name="logout" [size]="13" />
                Sign out
              </button>
            </div>
          </div>
        </aside>

        <main class="content" [class.wide]="true">
          <router-outlet />
        </main>
      } @else {
        <main class="signin">
          <div class="signin-card">
            <h1>Sign in</h1>
            <p class="subtitle">
              Tokens come from the local development issuer. It runs the same authentication
              pipeline an Entra ID deployment uses &mdash; only the issuer differs &mdash; and it is
              unavailable outside the Development environment.
            </p>

            <div class="field">
              <label for="tenant">Tenant</label>
              <input id="tenant" [(ngModel)]="tenant" (keydown.enter)="signIn()" />
            </div>

            <div class="field">
              <label for="user">User</label>
              <input id="user" [(ngModel)]="user" (keydown.enter)="signIn()" />
            </div>

            <div class="field">
              <label for="role">Role</label>
              <select id="role" [(ngModel)]="role">
                <option value="Viewer">Viewer &mdash; read customers and orders</option>
                <option value="User">User &mdash; run workflows, read knowledge</option>
                <option value="Support">Support &mdash; adds incidents and documents</option>
                <option value="Analyst">Analyst &mdash; may request a high-risk action</option>
                <option value="Admin">Admin &mdash; may approve one</option>
              </select>
            </div>

            @if (error()) {
              <div class="notice error">{{ error() }}</div>
            }

            <button (click)="signIn()" [disabled]="busy()" style="width:100%">
              {{ busy() ? 'Signing in...' : 'Sign in' }}
            </button>

            <p class="dim" style="font-size:12px;margin:16px 0 0">
              Sign in as <strong>acme</strong>, then again as <strong>contoso</strong>, and run the
              same knowledge search. The second tenant sees none of the first one's documents.
            </p>
          </div>
        </main>
      }
    </div>
  `,
  styles: [
    `
      .who {
        display: flex;
        align-items: center;
        gap: 8px;
        color: var(--text-subtle);
        font-size: 13px;
      }

      .who .tenant {
        padding: 2px 8px;
        border-radius: 3px;
        background: var(--b50);
        color: var(--b500);
        font-size: 11px;
        font-weight: 700;
        letter-spacing: 0.03em;
        text-transform: uppercase;
      }

      .session-card {
        display: flex;
        flex-direction: column;
        gap: 6px;
        padding: 12px;
        background: var(--n20);
        border-radius: 3px;
      }

      .session-card .roles {
        font-size: 13px;
        font-weight: 600;
        color: var(--n500);
      }

      .session-card .perms {
        margin-bottom: 4px;
        font-size: 12px;
        color: var(--text-subtlest);
      }

      /* Centred on the viewport rather than the content column, since there is no navigation
         beside it to balance against. */
      .signin {
        display: grid;
        place-items: center;
        min-height: 100vh;
        padding: calc(var(--topbar-height) + 24px) 16px 48px;
      }

      .signin-card {
        width: 100%;
        max-width: 420px;
        padding: 32px;
        background: var(--surface);
        border: 1px solid var(--border-subtle);
        border-radius: 6px;
        box-shadow: var(--shadow-overlay);
      }
    `,
  ],
})
export class App {
  protected readonly session = inject(Session);

  protected readonly primary: NavItem[] = [
    { path: '/chat', label: 'Chat', icon: 'chat' },
    { path: '/knowledge', label: 'Knowledge', icon: 'knowledge' },
    { path: '/workflows', label: 'Workflows', icon: 'workflows' },
  ];

  protected readonly admin: NavItem[] = [
    { path: '/approvals', label: 'Approvals', icon: 'approvals' },
    { path: '/capabilities', label: 'Capabilities', icon: 'capabilities' },
  ];

  protected tenant = 'acme';
  protected user = 'alice';
  protected role = 'Admin';

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected async signIn(): Promise<void> {
    if (this.busy()) {
      return;
    }

    this.busy.set(true);
    this.error.set(null);

    try {
      await this.session.signIn(this.tenant, this.user, [this.role]);
    } catch {
      // The overwhelmingly likely cause locally is that the API is not running, so say that
      // rather than surfacing a status code the reader would have to interpret.
      this.error.set('Could not reach the API. Is it running on http://localhost:5080?');
    } finally {
      this.busy.set(false);
    }
  }
}
