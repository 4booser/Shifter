/**
 * What a crash caught by a boundary turns into.
 *
 * A tab opened before a deploy keeps running the old build, and the first time
 * it needs a piece of code it has not loaded yet it asks for a file the new
 * build no longer has. That is no fault in the page: one reload brings the new
 * build and the page works. Anything else is reported and shown as a crash.
 */

/** When this tab last reloaded itself for a missing chunk. */
const RELOADED = 'shifter.chunk.reloaded';

/** A second missing chunk this soon after the reload means reloading does not help: it is shown, not reloaded again. */
const RELOAD_GUARD_MS = 60_000;

/** Whether an error is the browser failing to fetch a piece of the app's own code. */
export function isChunkError(error: unknown): boolean {
  if (!(error instanceof Error)) return false;

  return (
    error.name === 'ChunkLoadError' ||
    /Loading chunk [\w-]+ failed|Failed to load chunk|Loading CSS chunk|Importing a module script failed|error loading dynamically imported module|Failed to fetch dynamically imported module/i.test(
      error.message,
    )
  );
}

/**
 * Reloads the page once for a missing chunk. False where it did not: storage
 * is unavailable, or the tab already reloaded for one a moment ago, which a
 * reload loop would otherwise do forever against a server that keeps
 * answering the old page.
 */
export function reloadForNewBuild(now = Date.now()): boolean {
  try {
    const last = Number(sessionStorage.getItem(RELOADED));

    if (Number.isFinite(last) && last > 0 && now - last < RELOAD_GUARD_MS) return false;

    sessionStorage.setItem(RELOADED, String(now));
  } catch {
    return false;
  }

  window.location.reload();

  return true;
}
