/**
 * The code an invite link carries: shifter.ink/join?code=ABCD-1234, opened in
 * the app instead of the browser.
 *
 * The same reading as the site's /join page: upper case, twelve characters at
 * most, and no code at all below four, which is a link cut short in a message.
 * Anything but letters, digits and the dash is not part of a code the server
 * hands out, and is not typed into the field on somebody's behalf.
 */
export function inviteCode(raw: unknown): string | null {
  const value = Array.isArray(raw) ? raw[0] : raw;

  if (typeof value !== 'string') return null;

  const code = value.trim().toUpperCase().slice(0, 12);

  return /^[A-Z0-9-]{4,12}$/.test(code) ? code : null;
}

/** An invite that arrived before anybody was signed in, kept until somebody is. */
let held: string | null = null;

export const holdInvite = (code: string): void => {
  held = code;
};

/** The held invite, once: taken, it is gone. */
export const takeInvite = (): string | null => {
  const code = held;

  held = null;

  return code;
};

/** The path of a link the system hands the app, whichever form it came in: the site's address, the app's own scheme, or a bare path. */
const linkPath = (link: string): string => {
  const scheme = /^([a-z][\w+.-]*):\/\//i.exec(link);
  let rest = scheme === null ? link : link.slice(scheme[0].length);

  // https://shifter.ink/join: the host is not part of the path. shifter://join:
  // with the app's own scheme, the first word is.
  if (scheme !== null && /^https?$/i.test(scheme[1])) rest = rest.replace(/^[^/?#]*/, '');

  return rest.startsWith('/') ? rest : `/${rest}`;
};

/**
 * Where an invite link opened from outside goes, or null for a link that is
 * not an invite and goes where it says.
 *
 * Rewritten before any screen is opened, rather than by a screen that then
 * moves on: one more screen on the stack, opened over the tabs while the app
 * was running, would put a second copy of the tabs under the first. Somebody
 * signed in lands on the rota tab with the door open and the code in it.
 * Anybody else — signed out, or the app still reading the keychain on a cold
 * start — lands on the rota tab too, which sends whoever is signed out to sign
 * in, and the code waits to be taken once somebody is (see the root layout).
 */
export function inviteRedirect(link: string, signedIn: boolean): string | null {
  const [address] = linkPath(link).split('#');
  const [pathname, query = ''] = address.split('?');

  if (pathname.replace(/\/+$/, '') !== '/join') return null;

  const code = inviteCode(new URLSearchParams(query).get('code'));

  if (code === null) return '/schedule';

  if (signedIn) return `/schedule?join=${code}`;

  holdInvite(code);

  return '/schedule';
}
