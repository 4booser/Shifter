import { BUILD, clientHeaders } from '@/lib/build';

/** Sends the crashes the page collected before React existed, and the ones React caught after. */

const SENT = 'shifter.errs.sent';

interface ErrorWindow extends Window {
  __errs?: string[];
}

export function reportCollectedErrors(): void {
  const errors = (window as ErrorWindow).__errs;

  if (errors === undefined || errors.length === 0) return;

  // Same faults on a reload are the same faults.
  const signature = errors.join('|');

  try {
    if (sessionStorage.getItem(SENT) === signature) return;
    sessionStorage.setItem(SENT, signature);
  } catch {
    // Private mode, or storage full. Reporting once too often beats not at all.
  }

  send(errors.join(' ;; '));
}

/** Where a crash React caught was last reported, so a page that fails the same way on every render reports it once. */
const CAUGHT = 'shifter.errs.caught';

/**
 * Reports one error a boundary caught. The collected errors above are sent
 * once, two seconds after start, and a crash a boundary catches never reaches
 * the window's error event: without this, the page that broke was the one
 * nobody heard about.
 */
export function reportCaughtError(error: unknown): void {
  const text = error instanceof Error ? `${error.name}: ${error.message}` : String(error);
  const message = `caught: ${text}`.slice(0, 1000);
  const signature = `${window.location.pathname}|${message}`;

  try {
    if (sessionStorage.getItem(CAUGHT) === signature) return;
    sessionStorage.setItem(CAUGHT, signature);
  } catch {
    // As above: once too often beats not at all.
  }

  send(message);
}

function send(message: string): void {
  void fetch('/shifter/v1/status/client-error', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', ...clientHeaders() },
    body: JSON.stringify({
      message,
      path: window.location.pathname,
      build: BUILD,
    }),
    // A crash report must never become the reason a page waits.
    keepalive: true,
  }).catch(() => {
    // Nothing to do about it, and nothing worth telling the person using the
    // app: they already saw whatever broke.
  });
}
