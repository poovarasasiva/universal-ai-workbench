import { Injectable, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { DevToken } from './api.types';
import { API_BASE } from './api-base';

/**
 * Holds the signed-in identity.
 *
 * Tokens are obtained from the development issuer, which exists only in the Development
 * environment. That is deliberate on the API side: local development authenticates through the
 * same pipeline an Entra ID deployment uses, so this client talks to the real thing rather than
 * to a bypass.
 *
 * The consequence for this UI is that switching tenant or role is just requesting a different
 * token - which makes isolation and RBAC visible in the interface rather than only in tests.
 *
 * Signing out navigates from here rather than leaving each caller to remember. That is the fix
 * for a real bug: clearing the token hid the shell but left the router on the protected route
 * with its component still alive, because Angular runs guards on navigation, not when state
 * changes. The page stayed on screen and sign-out looked broken. Centralising it means a caller
 * cannot half-sign-out, which is exactly the mistake that produced the bug.
 */
@Injectable({ providedIn: 'root' })
export class Session {
  private readonly token = signal<DevToken | null>(null);

  readonly current = this.token.asReadonly();
  readonly isSignedIn = computed(() => this.token() !== null);
  readonly permissions = computed(() => this.token()?.permissions ?? []);

  private readonly router = inject(Router);

  constructor(private readonly http: HttpClient) {
    this.restore();
  }

  /** True when the caller holds the permission. Mirrors the server check; never replaces it. */
  has(permission: string): boolean {
    return this.permissions().includes(permission);
  }

  async signIn(tenantId: string, userId: string, roles: string[]): Promise<void> {
    const token = await firstValueFrom(
      this.http.post<DevToken>(`${API_BASE}/api/dev/token`, { tenantId, userId, roles }),
    );

    this.token.set(token);

    // Session storage rather than local: a token in this UI is a development convenience, and it
    // should not outlive the tab that created it.
    sessionStorage.setItem('workbench.token', JSON.stringify(token));
  }

  /**
   * Ends the session and leaves the protected area.
   *
   * The navigation is not decoration. Without it the token is gone but the router is still on
   * /chat, the page component is still instantiated, and its polling and subscriptions are still
   * running - signed out in name only.
   *
   * navigateByUrl rather than a redirect from the guard: the guard cannot help here, because no
   * navigation is in progress to intercept.
   */
  signOut(): void {
    this.token.set(null);
    sessionStorage.removeItem('workbench.token');

    void this.router.navigateByUrl('/sign-in');
  }

  bearer(): string | null {
    return this.token()?.accessToken ?? null;
  }

  private restore(): void {
    const stored = sessionStorage.getItem('workbench.token');
    if (!stored) {
      return;
    }

    try {
      this.token.set(JSON.parse(stored) as DevToken);
    } catch {
      // A corrupt entry is discarded rather than crashing startup. The cost is one sign-in.
      sessionStorage.removeItem('workbench.token');
    }
  }
}
