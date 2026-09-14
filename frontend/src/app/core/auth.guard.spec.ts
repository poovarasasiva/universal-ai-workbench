import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, Router, RouterStateSnapshot, UrlTree } from '@angular/router';
import { provideRouter } from '@angular/router';
import { beforeEach, describe, expect, it } from 'vitest';
import { signedIn, signedOut } from './auth.guard';
import { Session } from './session';

/**
 * Route guards.
 *
 * These are courtesy, not security - every endpoint behind these screens checks the token itself.
 * What is worth testing is the courtesy part: that an interrupted destination is remembered, so
 * signing in resumes where someone was going instead of dumping them on the default page.
 */
describe('auth guards', () => {
  let isSignedIn = false;

  beforeEach(() => {
    isSignedIn = false;

    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: Session,
          useValue: { isSignedIn: () => isSignedIn },
        },
      ],
    });
  });

  const run = (guard: typeof signedIn, url = '/workflows') =>
    TestBed.runInInjectionContext(() =>
      guard({} as ActivatedRouteSnapshot, { url } as RouterStateSnapshot),
    );

  describe('signedIn', () => {
    it('lets a signed-in caller through', () => {
      isSignedIn = true;

      expect(run(signedIn)).toBe(true);
    });

    it('sends an anonymous caller to sign-in', () => {
      const result = run(signedIn) as UrlTree;

      expect(result).toBeInstanceOf(UrlTree);
      expect(TestBed.inject(Router).serializeUrl(result)).toContain('/sign-in');
    });

    it('remembers where the caller was going', () => {
      // Without this, following a link to a specific workflow run and signing in lands you on
      // chat, and the run you were sent to is gone.
      const result = run(signedIn, '/workflows/abc-123') as UrlTree;
      const url = TestBed.inject(Router).serializeUrl(result);

      expect(url).toContain('next=');
      expect(decodeURIComponent(url)).toContain('/workflows/abc-123');
    });
  });

  describe('signedOut', () => {
    it('lets an anonymous caller reach sign-in', () => {
      expect(run(signedOut, '/sign-in')).toBe(true);
    });

    it('redirects a signed-in caller away from sign-in, which is a dead end for them', () => {
      isSignedIn = true;

      const result = run(signedOut, '/sign-in') as UrlTree;

      expect(TestBed.inject(Router).serializeUrl(result)).toContain('/chat');
    });
  });
});
