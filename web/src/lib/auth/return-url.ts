import { ownPath } from '@/lib/navigation/own-path';

/** Where a person lands when there is nowhere better to send them. */
export const HOME = '/dashboard';

/**
 * Where to go after signing in: the page the person was sent to sign in from,
 * when that is a page of this site, and the dashboard when it is anything else.
 *
 * The rule is ownPath, the one the phone follows too. The browser is then
 * asked for its own reading of the address against this site's origin, and
 * what it read is what gets followed — once that, too, has been held to the
 * rule, since a reading tidies an address and the tidied one is what counts.
 */
export function safeReturnUrl(
  target: string | null | undefined,
  origin: string,
  fallback: string = HOME,
): string {
  const asked = ownPath(target);

  if (asked === null) return fallback;

  try {
    const url = new URL(asked, origin);

    if (url.origin !== origin) return fallback;

    return ownPath(url.pathname + url.search + url.hash) ?? fallback;
  } catch {
    return fallback;
  }
}

/**
 * The sign-in page for somebody sent away from this page, with the way back.
 * The query goes along: a link that asks for something on the page, such as a
 * complaint from a listing's public page, still asks for it after signing in.
 */
export function loginFor(pathname: string, search: string = ''): string {
  return `/login?returnUrl=${encodeURIComponent(pathname + search)}`;
}
