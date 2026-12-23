import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, retry, throwError, timer } from 'rxjs';
import { Session } from './session';

/**
 * Attaches the bearer token and handles an expired one.
 *
 * The token endpoint itself is skipped, since asking for a token cannot require already having
 * one.
 */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const session = inject(Session);
  const token = session.bearer();

  const authorised =
    token && !request.url.includes('/api/dev/token')
      ? request.clone({ setHeaders: { Authorization: `Bearer ${token}` } })
      : request;

  return next(authorised).pipe(
    catchError((error: HttpErrorResponse) => {
      // A 401 here means the token expired mid-session. Clearing it returns the user to sign-in
      // rather than leaving every subsequent request to fail silently.
      if (error.status === 401) {
        session.signOut();
      }

      return throwError(() => error);
    }),
  );
};

const RETRIES = 3;
const MAX_WAIT_SECONDS = 30;

/**
 * Waits out a rate limit on reads, so a busy minute looks like a slow load rather than a failure.
 * Only GETs: repeating anything else could repeat its effect.
 */
export const rateLimitRetryInterceptor: HttpInterceptorFn = (request, next) => {
  if (request.method !== 'GET') {
    return next(request);
  }

  return next(request).pipe(
    retry({
      count: RETRIES,
      delay: (error: HttpErrorResponse, attempt) => {
        if (error.status !== 429) {
          return throwError(() => error);
        }

        // The sliding window limiter does not always say when to return, so back off: 5, 10, 15s.
        const seconds = Number(error.headers?.get('Retry-After')) || attempt * 5;
        return timer(Math.min(seconds, MAX_WAIT_SECONDS) * 1000);
      },
    }),
  );
};
