/*
 * What a password may be. One copy, read by the web and by the phone, so the
 * hint under a field and the check before a send say what the server will.
 *
 * The server carries the same rule in PasswordRules.cs, and all three are held
 * to one set of cases in shared/auth/password-rules.cases.json: a change here
 * is a change in both copies.
 *
 * This is asked where a password is set — registration, a reset, a change —
 * and never at sign-in. What a password is made of was settled when it was
 * set, so a sign-in form sends what was typed and lets the server compare it.
 */

/** Counted as the server counts: in UTF-16 units, which is what length gives. */
export const PASSWORD_MIN_LENGTH = 8;

/**
 * The hash reads the first 72 bytes of a password and ignores the rest, so
 * anything longer would be accepted and then only partly checked. Bytes of
 * UTF-8, because that is what it counts: 72 Latin letters, or 36 Cyrillic ones.
 */
export const PASSWORD_MAX_BYTES = 72;

/** The bound a password breaks, in the words the shared cases use. */
export type PasswordProblem = 'short' | 'long';

const isLowSurrogate = (unit: number): boolean => unit >= 0xdc00 && unit <= 0xdfff;

/** How many bytes a text takes in UTF-8. Counted by hand, so it is the same count wherever this runs. */
export function utf8Length(text: string): number {
  let bytes = 0;

  for (let index = 0; index < text.length; index++) {
    const unit = text.charCodeAt(index);

    if (unit < 0x80) {
      bytes += 1;
    } else if (unit < 0x800) {
      bytes += 2;
    } else if (unit >= 0xd800 && unit <= 0xdbff && isLowSurrogate(text.charCodeAt(index + 1))) {
      // A pair of units is one character, and four bytes.
      bytes += 4;
      index++;
    } else {
      // Half a pair on its own included: an encoder writes the replacement
      // character in its place, three bytes, and the server counts it so too.
      bytes += 3;
    }
  }

  return bytes;
}

/**
 * The form a password is kept in: composed, NFC, as the server keeps it. The
 * same letter can be typed as one character or as a letter and a mark after
 * it, and the server makes the two one password before it counts or hashes.
 * Guarded, so an engine without normalize counts what was typed.
 */
export function keptForm(password: string): string {
  try {
    return typeof password.normalize === 'function' ? password.normalize('NFC') : password;
  } catch {
    return password;
  }
}

/** Names the bound a password breaks, or null when it may be set. Judged in the form it is kept in. */
export function passwordProblem(password: string): PasswordProblem | null {
  const kept = keptForm(password);

  if (kept.length < PASSWORD_MIN_LENGTH) return 'short';

  return utf8Length(kept) > PASSWORD_MAX_BYTES ? 'long' : null;
}
