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
