import { Injectable, computed, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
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
 */
@Injectable({ providedIn: 'root' })
export class Session {
  private readonly token = signal<DevToken | null>(null);

  readonly current = this.token.asReadonly();
  readonly isSignedIn = computed(() => this.token() !== null);
  readonly permissions = computed(() => this.token()?.permissions ?? []);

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

  signOut(): void {
    this.token.set(null);
    sessionStorage.removeItem('workbench.token');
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
