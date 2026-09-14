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
const STORAGE_KEY = 'workbench.token';

/** setTimeout stores its delay in a signed 32-bit int; longer delays fire immediately. */
const MAX_TIMEOUT_MS = 2_147_483_647;

@Injectable({ providedIn: 'root' })
export class Session {
  private readonly token = signal<DevToken | null>(null);
  private readonly expiresAtState = signal<number | null>(null);
  private expiryTimer?: ReturnType<typeof setTimeout>;

  readonly current = this.token.asReadonly();

  /** When this session stops being valid, as epoch milliseconds. Null when signed out. */
  readonly expiresAt = this.expiresAtState.asReadonly();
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

    this.adopt(token, Date.now() + token.expiresInSeconds * 1000);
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
    this.discard();

    void this.router.navigateByUrl('/sign-in');
  }

  bearer(): string | null {
    return this.token()?.accessToken ?? null;
  }

  /**
   * Takes a token and the moment it stops being valid.
   *
   * The absolute time is stored, not the lifetime the API returned. expiresInSeconds is measured
   * from the instant of issue, so a stored token carries the same "3600" forever - after a refresh
   * an hour later it still claims a full hour left. That is how an expired session used to survive
   * a reload: the shell rendered, the user started working, and the first request came back 401.
   */
  private adopt(token: DevToken, expiresAt: number): void {
    this.token.set(token);
    this.expiresAtState.set(expiresAt);

    try {
      // Session storage rather than local: a token here is a development convenience and should
      // not outlive the tab that created it. It also means a second tab starts signed out, which
      // is the honest behaviour for a per-tab session.
      sessionStorage.setItem(STORAGE_KEY, JSON.stringify({ token, expiresAt }));
    } catch {
      // Storage unavailable. The session still works for this page; it simply will not survive a
      // refresh, which is a far smaller problem than refusing to sign in.
    }

    this.scheduleExpiry(expiresAt);
  }

  private discard(): void {
    this.clearExpiryTimer();
    this.token.set(null);
    this.expiresAtState.set(null);

    try {
      sessionStorage.removeItem(STORAGE_KEY);
    } catch {
      // Nothing to remove if storage is unavailable.
    }
  }

  /**
   * Ends the session the moment the token dies, rather than waiting for a request to discover it.
   *
   * Without this the application looks signed in until the next call fails, so the first thing a
   * user learns about the expiry is that an action they just took did not happen. Signing out at
   * the boundary is both more honest and less destructive.
   */
  private scheduleExpiry(expiresAt: number): void {
    this.clearExpiryTimer();

    const remaining = expiresAt - Date.now();

    if (remaining <= 0) {
      this.signOut();
      return;
    }

    // setTimeout is clamped to a signed 32-bit delay; anything longer fires immediately, which
    // would sign the user out at once. Token lifetimes here are an hour, but the guard costs a
    // line and removes a very confusing failure if that is ever raised.
    if (remaining > MAX_TIMEOUT_MS) {
      return;
    }

    this.expiryTimer = setTimeout(() => this.signOut(), remaining);
  }

  private clearExpiryTimer(): void {
    if (this.expiryTimer !== undefined) {
      clearTimeout(this.expiryTimer);
      this.expiryTimer = undefined;
    }
  }

  private restore(): void {
    let stored: string | null = null;

    try {
      stored = sessionStorage.getItem(STORAGE_KEY);
    } catch {
      return;
    }

    if (!stored) {
      return;
    }

    try {
      const session = JSON.parse(stored) as { token: DevToken; expiresAt: number };

      // An expired token is not restored. Restoring it would render the whole application to
      // someone whose session has already ended, and the server would refuse every request.
      if (!session?.token || !session.expiresAt || Date.now() >= session.expiresAt) {
        this.discard();
        return;
      }

      this.adopt(session.token, session.expiresAt);
    } catch {
      // A corrupt entry is discarded rather than crashing startup. The cost is one sign-in.
      this.discard();
    }
  }
}
