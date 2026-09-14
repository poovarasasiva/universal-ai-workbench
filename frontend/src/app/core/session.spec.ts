import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Session } from './session';
import { Conversation } from './conversation';
import { ChatStream } from './chat-stream';
import { WorkbenchApi } from './workbench.api';

/**
 * The authentication lifecycle.
 *
 * These tests exist because sign-out was reported as not working, and the cause was not the
 * button. Clearing the token hid the shell but left the router on the protected route with its
 * component still alive: Angular runs guards on navigation, not when state changes. So the page
 * stayed on screen, its polling kept running, and the user was signed out in name only.
 *
 * The second half is subtler and worse: the conversation service is root-provided, so it outlived
 * the session. Signing out and in as another tenant showed the previous tenant's transcript still
 * sitting there - a leak in the interface, even though the server never sent it to the new session.
 */
describe('Session', () => {
  const TOKEN = {
    accessToken: 'header.payload.signature',
    tenantId: 'acme',
    userId: 'alice',
    roles: ['Admin'],
    permissions: ['admin.manage', 'order.read'],
    tokenType: 'Bearer',
    expiresInSeconds: 3600,
  };

  let http: HttpTestingController;
  let session: Session;
  let router: Router;

  beforeEach(() => {
    sessionStorage.clear();

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        // Sign-out navigates for real here. Without a route to land on, every navigation rejects
        // with NG04002 and the run reports unhandled errors while still passing - which is worse
        // than a failure, because it is noise everyone learns to ignore.
        provideRouter([{ path: 'sign-in', children: [] }]),
      ],
    });

    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(Session);
    router = TestBed.inject(Router);
  });

  const signIn = async (tenant = 'acme', user = 'alice', roles = ['Admin']) => {
    const pending = session.signIn(tenant, user, roles);

    http
      .expectOne((request) => request.url.includes('/api/dev/token'))
      .flush({ ...TOKEN, tenantId: tenant, userId: user, roles });

    await pending;
  };

  it('holds no identity before signing in', () => {
    expect(session.isSignedIn()).toBe(false);
    expect(session.current()).toBeNull();
  });

  it('holds the identity the issuer returned', async () => {
    await signIn();

    expect(session.isSignedIn()).toBe(true);
    expect(session.current()?.userId).toBe('alice');
    expect(session.permissions()).toContain('admin.manage');
  });

  it('survives a page refresh', async () => {
    await signIn();

    // A second instance, as after a reload: the identity comes back from storage.
    const restored = TestBed.runInInjectionContext(
      () => new Session(TestBed.inject(HttpTestingController) as never),
    );

    expect(restored.isSignedIn()).toBe(true);
  });

  describe('expiry', () => {
    it('records when the session actually ends, not how long it was given', async () => {
      // expiresInSeconds is measured from the instant of issue. Storing it verbatim means a token
      // read back an hour later still claims a full hour remaining.
      const before = Date.now();
      await signIn();

      const expiresAt = session.expiresAt();

      expect(expiresAt).not.toBeNull();
      expect(expiresAt!).toBeGreaterThanOrEqual(before + 3_600_000);
    });

    it('refuses to restore an expired token', async () => {
      // The defect this fixes: the shell rendered for someone whose session had already ended,
      // and they found out when an action they took came back 401.
      await signIn();

      const stored = JSON.parse(sessionStorage.getItem('workbench.token')!);
      stored.expiresAt = Date.now() - 1000;
      sessionStorage.setItem('workbench.token', JSON.stringify(stored));

      const restored = TestBed.runInInjectionContext(
        () => new Session(TestBed.inject(HttpTestingController) as never),
      );

      expect(restored.isSignedIn()).toBe(false);
      expect(sessionStorage.getItem('workbench.token')).toBeNull();
    });

    it('signs out by itself when the token dies while the tab is open', async () => {
      vi.useFakeTimers();

      try {
        const pending = session.signIn('acme', 'alice', ['Admin']);
        http
          .expectOne((request) => request.url.includes('/api/dev/token'))
          .flush({ ...TOKEN, expiresInSeconds: 60 });
        await pending;

        expect(session.isSignedIn()).toBe(true);

        vi.advanceTimersByTime(60_001);

        expect(session.isSignedIn()).toBe(false);
      } finally {
        vi.useRealTimers();
      }
    });

    it('discards a token stored without an expiry', async () => {
      // An older stored shape, or a hand-edited one. Treated as unusable rather than trusted.
      sessionStorage.setItem('workbench.token', JSON.stringify({ token: TOKEN }));

      const restored = TestBed.runInInjectionContext(
        () => new Session(TestBed.inject(HttpTestingController) as never),
      );

      expect(restored.isSignedIn()).toBe(false);
    });
  });

  describe('signing out', () => {
    it('clears the identity', async () => {
      await signIn();

      session.signOut();

      expect(session.isSignedIn()).toBe(false);
      expect(session.current()).toBeNull();
    });

    it('clears the stored token, so a refresh does not restore it', async () => {
      await signIn();

      session.signOut();

      expect(sessionStorage.getItem('workbench.token')).toBeNull();
    });

    it('leaves the protected route', async () => {
      // The actual bug. Without navigating, the router stays on /chat with the component alive
      // and its polling running - signed out in name only.
      const navigate = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

      await signIn();
      session.signOut();

      expect(navigate).toHaveBeenCalledWith('/sign-in');
    });

    it('reports no permissions once signed out', async () => {
      await signIn();

      session.signOut();

      expect(session.permissions()).toEqual([]);
      expect(session.has('admin.manage')).toBe(false);
    });
  });
});

/**
 * State that outlives a session.
 *
 * Root-provided services survive sign-out by design - that is what makes the conversation survive
 * a visit to Knowledge. It also means they must be told when the session they belong to has ended.
 */
describe('Conversation across sessions', () => {
  let session: Session;
  let conversation: Conversation;
  let http: HttpTestingController;

  beforeEach(() => {
    sessionStorage.clear();

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([{ path: 'sign-in', children: [] }]),
        { provide: ChatStream, useValue: { send: () => new Promise(() => {}) } },
        { provide: WorkbenchApi, useValue: { audit: () => ({ subscribe: () => {} }) } },
      ],
    });

    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(Session);
    conversation = TestBed.inject(Conversation);
  });

  const signIn = (tenant: string, user: string) => {
    const pending = session.signIn(tenant, user, ['Admin']);

    http
      .expectOne((request) => request.url.includes('/api/dev/token'))
      .flush({
        accessToken: 'token',
        tenantId: tenant,
        userId: user,
        roles: ['Admin'],
        permissions: [],
        expiresAt: '2099-01-01T00:00:00Z',
      });

    return pending.then(() => {
      // Let the identity effect settle before the test acts. In the application this happens on
      // the next change detection, long before anyone can type; doing it here keeps the test
      // testing the rule rather than the order two unrelated things happened to run in.
      TestBed.tick();
    });
  };

  it('discards the thread when the session ends', async () => {
    await signIn('acme', 'alice');
    void conversation.send('What is the status of ORD-1001?');
    TestBed.tick();

    expect(conversation.messages().length).toBeGreaterThan(0);

    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    session.signOut();
    TestBed.tick();

    expect(conversation.messages()).toHaveLength(0);
  });

  it('does not show one tenant the previous tenant transcript', async () => {
    // The leak. Same browser, same root-provided service, different tenant.
    await signIn('acme', 'alice');
    void conversation.send('Acme confidential question');
    TestBed.tick();

    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    session.signOut();
    TestBed.tick();

    await signIn('contoso', 'carl');
    TestBed.tick();

    expect(conversation.messages()).toHaveLength(0);
  });

  it('clears the thread when the same browser switches user within a tenant', async () => {
    // Roles differ, so what the assistant may do differs. Carrying alice's thread into bob's
    // session would show answers bob may not be entitled to see.
    await signIn('acme', 'alice');
    void conversation.send('alice question');
    TestBed.tick();

    await signIn('acme', 'bob');
    TestBed.tick();

    expect(conversation.messages()).toHaveLength(0);
  });
});
