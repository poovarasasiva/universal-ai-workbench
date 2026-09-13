import { Injectable, computed, effect, signal } from '@angular/core';

/** What the user chose. "system" is a choice too - it means "keep following the OS". */
export type ThemePreference = 'system' | 'light' | 'dark';

/** What is actually on screen once the preference has been resolved. */
export type ResolvedTheme = 'light' | 'dark';

const STORAGE_KEY = 'workbench.theme';

/**
 * Which theme the application is wearing.
 *
 * Three states, not two. A user who has never expressed a preference is not the same as one who
 * chose light: the first should follow the OS when it changes at sunset, the second should not.
 * Collapsing them is the usual reason an app "forgets" the setting, or overrides a deliberate
 * choice the moment the system flips.
 *
 * The resolved theme is written to the root element as `data-theme`, which every token in
 * styles.css keys off. No component reads this service to pick a colour - they use tokens, so a
 * theme change is a repaint rather than a re-render.
 */
@Injectable({ providedIn: 'root' })
export class Theme {
  private readonly system = signal<ResolvedTheme>(systemTheme());
  private readonly preferenceState = signal<ThemePreference>(storedPreference());

  readonly preference = this.preferenceState.asReadonly();

  readonly resolved = computed<ResolvedTheme>(() => {
    const preference = this.preferenceState();
    return preference === 'system' ? this.system() : preference;
  });

  constructor() {
    // Tracks the OS while the preference is "system". Kept subscribed even when it is not, so
    // switching back to "system" is immediately correct rather than correct after the next change.
    const query = window.matchMedia?.('(prefers-color-scheme: dark)');

    query?.addEventListener('change', (event) =>
      this.system.set(event.matches ? 'dark' : 'light'),
    );

    effect(() => {
      const resolved = this.resolved();
      const root = document.documentElement;

      root.dataset['theme'] = resolved;

      // Tells the browser which way its own chrome should lean - form controls it draws itself,
      // scrollbars, the flash of background before paint.
      root.style.colorScheme = resolved;
    });
  }

  set(preference: ThemePreference): void {
    this.preferenceState.set(preference);

    try {
      localStorage.setItem(STORAGE_KEY, preference);
    } catch {
      // Private browsing, or storage disabled. The theme still applies for this session; only
      // remembering it fails, and that is not worth interrupting anyone over.
    }
  }

  /** Light to dark and back. Lands on an explicit choice, which stops following the OS. */
  toggle(): void {
    this.set(this.resolved() === 'dark' ? 'light' : 'dark');
  }
}

function systemTheme(): ResolvedTheme {
  return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

function storedPreference(): ThemePreference {
  try {
    const stored = localStorage.getItem(STORAGE_KEY);

    if (stored === 'light' || stored === 'dark' || stored === 'system') {
      return stored;
    }
  } catch {
    // Unreadable storage is the same as no preference: follow the system.
  }

  return 'system';
}
