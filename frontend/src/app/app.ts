import { Component, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { Session } from './core/session';

/**
 * Application shell.
 *
 * The sign-in panel exposes tenant, user and roles as plain inputs because that is the most
 * useful thing this UI can offer during development: switching tenant and re-running the same
 * query is how isolation becomes visible rather than merely asserted, and dropping to a weaker
 * role is how the permission model becomes visible.
 */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, FormsModule],
  template: `
    <div class="shell">
      <aside class="sidebar">
        <div class="brand">
          Universal AI Workbench
          <small>Agentic AI platform</small>
        </div>

        @if (session.isSignedIn()) {
          <nav class="nav">
            <a routerLink="/chat" routerLinkActive="active">Chat</a>
            <a routerLink="/knowledge" routerLinkActive="active">Knowledge</a>
            <a routerLink="/workflows" routerLinkActive="active">Workflows</a>
            <a routerLink="/approvals" routerLinkActive="active">Approvals</a>
            <a routerLink="/capabilities" routerLinkActive="active">Capabilities</a>
          </nav>

          <div style="margin-top:auto">
            <div class="card" style="margin:0;padding:0.75rem 0.85rem">
              <div class="mono" style="font-size:0.8rem">
                {{ session.current()?.userId }}
                <span class="dim">&#64;</span>
                {{ session.current()?.tenantId }}
              </div>
              <div class="dim" style="font-size:0.75rem;margin:0.25rem 0 0.6rem">
                {{ session.current()?.roles?.join(', ') }}
                &middot;
                {{ session.permissions().length }} permissions
              </div>
              <button class="secondary" style="width:100%" (click)="session.signOut()">
                Sign out
              </button>
            </div>
          </div>
        }
      </aside>

      <main class="content">
        @if (session.isSignedIn()) {
          <router-outlet />
        } @else {
          <h1>Sign in</h1>
          <p class="subtitle">
            Tokens come from the local development issuer. It runs the same authentication
            pipeline an Entra ID deployment uses &mdash; only the issuer differs &mdash; and it is
            unavailable outside the Development environment.
          </p>

          <div class="card" style="max-width:26rem">
            <div class="field">
              <label for="tenant">Tenant</label>
              <input id="tenant" [(ngModel)]="tenant" />
            </div>

            <div class="field">
              <label for="user">User</label>
              <input id="user" [(ngModel)]="user" />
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

            <button (click)="signIn()" [disabled]="busy()">
              {{ busy() ? 'Signing in...' : 'Sign in' }}
            </button>

            <p class="dim" style="font-size:0.82rem;margin:0.9rem 0 0">
              Sign in as <strong>acme</strong>, then again as <strong>contoso</strong>, and run the
              same knowledge search. The second tenant sees none of the first one's documents.
            </p>
          </div>
        }
      </main>
    </div>
  `,
})
export class App {
  protected readonly session = inject(Session);

  protected tenant = 'acme';
  protected user = 'alice';
  protected role = 'Admin';

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  protected async signIn(): Promise<void> {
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
