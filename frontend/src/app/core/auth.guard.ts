import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { Session } from './session';

/**
 * Keeps unauthenticated callers on the sign-in page.
 *
 * A functional guard: no class, no provider, and it reads as the single expression it is.
 *
 * This is a routing convenience and nothing more. Every endpoint behind these screens checks the
 * token itself - if this guard were deleted the application would still be secure and would only
 * be ruder about it. Worth stating, because a guard named "auth" is easy to mistake for the thing
 * enforcing access.
 */
export const signedIn: CanActivateFn = (_route, state) => {
  const session = inject(Session);
  const router = inject(Router);

  if (session.isSignedIn()) {
    return true;
  }

  // Carries where the caller was going, so signing in resumes it rather than dropping them on the
  // default page - the difference between a tool that remembers and one that does not.
  return router.createUrlTree(['/sign-in'], { queryParams: { next: state.url } });
};

/** Keeps a signed-in caller off the sign-in page, which would otherwise be a dead end. */
export const signedOut: CanActivateFn = () => {
  const session = inject(Session);
  const router = inject(Router);

  return session.isSignedIn() ? router.createUrlTree(['/chat']) : true;
};
