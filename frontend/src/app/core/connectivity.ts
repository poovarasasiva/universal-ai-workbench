import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { API_BASE } from './api-base';

export type Connection = 'online' | 'offline' | 'unreachable';

const RECHECK_MS = 5000;

/**
 * Whether the app can reach its server.
 *
 * A failed request only raises a suspicion: a 503 can be a real answer from a healthy API. The
 * liveness probe decides, and keeps probing until the server is back.
 */
@Injectable({ providedIn: 'root' })
export class Connectivity {
  private readonly state = signal<Connection>('online');
  readonly connection = this.state.asReadonly();
  readonly checking = signal(false);
  private timer?: ReturnType<typeof setTimeout>;

  constructor() {
    const offline = () => this.fail('offline');
    const online = () => void this.check();

    window.addEventListener('offline', offline);
    window.addEventListener('online', online);
    inject(DestroyRef).onDestroy(() => {
      window.removeEventListener('offline', offline);
      window.removeEventListener('online', online);
      clearTimeout(this.timer);
    });
  }

  async check(): Promise<void> {
    if (this.checking()) {
      return;
    }

    clearTimeout(this.timer);
    this.checking.set(true);

    // fetch rather than HttpClient, so the probe cannot trigger the interceptor that called it.
    const alive = await fetch(`${API_BASE}/health/live`, { cache: 'no-store' })
      .then((response) => response.ok)
      .catch(() => false);

    this.checking.set(false);

    if (alive) {
      this.state.set('online');
    } else {
      this.fail(navigator.onLine ? 'unreachable' : 'offline');
    }
  }

  private fail(state: Connection): void {
    this.state.set(state);
    clearTimeout(this.timer);
    this.timer = setTimeout(() => void this.check(), RECHECK_MS);
  }
}

/** Asks Connectivity to look whenever a request fails the way a dead server or network does. */
export const connectivityInterceptor: HttpInterceptorFn = (request, next) => {
  const connectivity = inject(Connectivity);

  return next(request).pipe(
    catchError((error: HttpErrorResponse) => {
      if ([0, 500, 502, 503, 504].includes(error.status)) {
        void connectivity.check();
      }

      return throwError(() => error);
    }),
  );
};
