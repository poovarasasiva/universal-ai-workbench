import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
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
