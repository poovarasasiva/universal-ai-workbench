import { inject } from '@angular/core';
import { NavigationError, Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { filter } from 'rxjs';

/** Marks that this tab has already reloaded for a given URL, so a genuine failure cannot loop. */
const RETRY_KEY = 'workbench.chunk-reload';

/**
 * Recognises a lazy chunk that could not be fetched.
 *
 * The wording differs by browser and none of it is standardised, so this matches the phrases the
 * major engines actually produce rather than pretending there is a single error type.
 */
function isChunkLoadFailure(error: unknown): boolean {
  const message = error instanceof Error ? error.message : String(error ?? '');

  return (
    message.includes('Failed to fetch dynamically imported module') || // Chrome, Edge
    message.includes('error loading dynamically imported module') || // Firefox
    message.includes('Importing a module script failed') || // Safari
    message.includes('ChunkLoadError')
  );
}

/**
 * Recovers from a lazy route whose JavaScript is no longer on the server.
 *
 * This is deliberately a reload and not a retry, because a retry cannot work. Every screen here is
 * lazy-loaded, so navigating fetches a chunk by a filename the running application was told about
 * when index.html was first served. If the server has moved on - a redeploy with new content
 * hashes, or the dev server rebuilding underneath an open tab - that filename is simply gone.
 * Requesting it again asks for the same dead URL. The only thing that can recover is fetching
 * index.html again to learn the current filenames, which means a real page load.
 *
 * So the fix is: reload once, straight to where the user was going. They land on the page they
 * asked for and, in the common case, never learn anything went wrong.
 *
 * The guard against looping matters. If a chunk is missing for some other reason - a bad build, a
 * broken CDN path - reloading forever would spin the browser instead of surfacing the problem. One
 * attempt per URL, recorded per tab, then the error is allowed through to be reported normally.
 *
 * Not a workaround for a bug in this application: it is the correct handling of a deployment that
 * changed under a client that was already running, which is a property of every app that ships
 * hashed chunks.
 */
export function recoverFromStaleChunks(): void {
  const router = inject(Router);

  router.events
    .pipe(
      filter((event): event is NavigationError => event instanceof NavigationError),
      takeUntilDestroyed(),
    )
    .subscribe((event) => {
      if (!isChunkLoadFailure(event.error)) {
        return;
      }

      let alreadyTried: string | null = null;

      try {
        alreadyTried = sessionStorage.getItem(RETRY_KEY);
      } catch {
        // Storage unavailable. Without it a loop cannot be detected, so do not reload at all -
        // an unhelpful error beats a browser spinning on the same URL.
        return;
      }

      if (alreadyTried === event.url) {
        // Already reloaded for this destination and the chunk is still missing. Something is
        // genuinely wrong with the deployment; let it surface rather than hiding it in a loop.
        return;
      }

      try {
        sessionStorage.setItem(RETRY_KEY, event.url);
      } catch {
        return;
      }

      // assign rather than reload: reload would re-request the page the user is leaving, and they
      // asked to go somewhere else.
      window.location.assign(event.url);
    });
}

/**
 * Forgets the recovery marker after a navigation succeeds.
 *
 * Without this, one bad deploy would leave a tab permanently unable to retry that URL for the rest
 * of the session, long after the next deploy fixed it.
 */
export function clearChunkRecoveryMarker(): void {
  try {
    sessionStorage.removeItem(RETRY_KEY);
  } catch {
    // Nothing to clear if storage is unavailable.
  }
}
