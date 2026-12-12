/*
 * The session as both clients see it: where it lives on the server, and whose
 * it is. One copy, read by the web and by the phone. The phone once asked for
 * a renewal at an address the server never had, and every session there ended
 * a quarter of an hour after it began.
 *
 * The server declares these addresses in AuthController.cs, and a test on each
 * client reads that file and holds this list to it.
 */

export const AUTH_BASE = '/shifter/v1/auth';

export const AUTH_PATHS = {
  login: `${AUTH_BASE}/user/login`,
  loginSecondFactor: `${AUTH_BASE}/user/login/2fa`,
  register: `${AUTH_BASE}/user/register`,
  google: `${AUTH_BASE}/google`,
  refresh: `${AUTH_BASE}/refresh`,
  logout: `${AUTH_BASE}/logout`,
  logoutEverywhere: `${AUTH_BASE}/logout/all`,
} as const;

/**
 * The palette a person saved to reuse, kept on the account. Apart from the
 * list above: that one is the session's own POSTs, and this is a PUT.
 */
export const AUTH_COLOURS = `${AUTH_BASE}/colours`;

/** The claim the server writes the account id under: ClaimTypes.NameIdentifier. The token carries no `sub`. */
const ACCOUNT_CLAIM = 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier';

/**
 * Whose account an access token speaks for, read from the token itself. Not a
 * check of anything: the server checks the signature. This only lets work kept
 * on the device for later, such as a day saved without a network, say whose it
 * is, so that it goes out under that account and nobody else's.
 */
export function accountOf(accessToken: string | null | undefined): string | null {
  const payload = accessToken?.split('.')[1];

  if (payload === undefined || payload === '') return null;

  try {
    const base64 = payload.replace(/-/g, '+').replace(/_/g, '/');
    const claims = JSON.parse(atob(base64 + '='.repeat((4 - (base64.length % 4)) % 4))) as Record<string, unknown>;
    // The short spellings too, should the server ever write it the way a
    // descriptor-built token does.
    const id = claims[ACCOUNT_CLAIM] ?? claims['nameid'] ?? claims['sub'];

    return typeof id === 'string' || typeof id === 'number' ? String(id) : null;
  } catch {
    return null;
  }
}
