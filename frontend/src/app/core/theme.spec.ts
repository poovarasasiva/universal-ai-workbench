import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Theme } from './theme';

/**
 * Theme resolution.
 *
 * The behaviour worth protecting is the three-state model. "Follow the system" is a choice
 * distinct from "light", and every app that collapses them into a boolean ends up either
 * forgetting the user's preference or overriding a deliberate choice when the OS flips at sunset.
 * Two of the tests below are specifically about the explicit choice beating the OS in BOTH
 * directions, which is the half that usually gets missed.
 */
describe('Theme', () => {
  let systemPrefersDark: boolean;
  let listeners: ((event: { matches: boolean }) => void)[];

  beforeEach(() => {
    systemPrefersDark = false;
    listeners = [];

    localStorage.clear();
    delete document.documentElement.dataset['theme'];

    vi.stubGlobal(
      'matchMedia',
      vi.fn((query: string) => ({
        matches: query.includes('dark') ? systemPrefersDark : !systemPrefersDark,
        media: query,
        addEventListener: (_name: string, handler: (event: { matches: boolean }) => void) =>
          listeners.push(handler),
        removeEventListener: () => {},
      })),
    );
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  const create = () => TestBed.runInInjectionContext(() => new Theme());

  /** Pretends the operating system switched appearance. */
  const systemChangesTo = (dark: boolean) => {
    systemPrefersDark = dark;
    listeners.forEach((handler) => handler({ matches: dark }));
    TestBed.tick();
  };

  it('follows the system when nothing has been chosen', () => {
    systemPrefersDark = true;

    const theme = create();

    expect(theme.preference()).toBe('system');
    expect(theme.resolved()).toBe('dark');
  });

  it('keeps following the system as it changes', () => {
    const theme = create();
    expect(theme.resolved()).toBe('light');

    systemChangesTo(true);

    expect(theme.resolved()).toBe('dark');
  });

  it('lets an explicit dark choice win over a light system', () => {
    const theme = create();

    theme.set('dark');

    expect(theme.resolved()).toBe('dark');
  });

  it('lets an explicit light choice win over a dark system', () => {
    // The direction that is usually broken. An app that only handles "force dark" will quietly
    // turn itself dark on a machine set to dark, overriding someone who asked for light.
    systemPrefersDark = true;
    const theme = create();

    theme.set('light');

    expect(theme.resolved()).toBe('light');
  });

  it('stops following the system once a choice is made', () => {
    const theme = create();
    theme.set('light');

    systemChangesTo(true);

    expect(theme.resolved()).toBe('light');
  });

  it('follows the system again when the choice is returned to system', () => {
    systemPrefersDark = true;
    const theme = create();

    theme.set('light');
    theme.set('system');

    expect(theme.resolved()).toBe('dark');
  });

  it('remembers the choice across a reload', () => {
    create().set('dark');

    // A fresh instance, as after a page load.
    expect(create().preference()).toBe('dark');
  });

  it('writes the resolved theme onto the root element', () => {
    const theme = create();

    theme.set('dark');
    TestBed.tick();

    expect(document.documentElement.dataset['theme']).toBe('dark');
    expect(document.documentElement.style.colorScheme).toBe('dark');
  });

  it('toggles to an explicit choice rather than back to following the system', () => {
    const theme = create();

    theme.toggle();

    expect(theme.resolved()).toBe('dark');
    expect(theme.preference()).toBe('dark');
  });

  it('still applies a theme when storage cannot be written', () => {
    // Private browsing, or site data blocked. Failing to remember a preference must not stop the
    // application from honouring it for this session.
    const theme = create();

    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('storage disabled');
    });

    expect(() => theme.set('dark')).not.toThrow();
    expect(theme.resolved()).toBe('dark');

    vi.restoreAllMocks();
  });

  it('treats a corrupt stored value as no preference', () => {
    localStorage.setItem('workbench.theme', 'chartreuse');

    expect(create().preference()).toBe('system');
  });
});
