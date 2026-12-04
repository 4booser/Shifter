import { ownPath } from '@/lib/own-path';

/**
 * The screen a notification opens, or null when the path it carries is not one
 * of the app's.
 *
 * The path arrives with the notification, so it is held to the rule every
 * address the app is handed is held to: a path of its own. The router opens
 * anything else outside the app — a page in a browser, the dialler — and a
 * tap on a notification is not for that.
 */
export function notificationRoute(path: unknown): string | null {
  const own = ownPath(path);

  if (own === null) return null;

  // The server speaks in web paths; the tabs answer to the same names, with
  // two exceptions. The calendar is the first tab, and the app has no team
  // page of its own: who is waiting to be let in is answered on the rota tab.
  if (own.startsWith('/dashboard')) return '/';

  if (own === '/team' || own.startsWith('/team?')) return '/schedule';

  return own;
}
