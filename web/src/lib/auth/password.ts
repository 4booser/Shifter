import { passwordProblem } from '@/lib/auth/password-rules';

/*
 * The words for the password rule. The rule itself is shared with the phone
 * and held to the server's; these are the sentences this client says about it,
 * kept in one place so that every form a password is set in says the same.
 *
 * They are dictionary keys, handed to t() by the page.
 */

/** The hint under every field a new password is typed into. */
export const PASSWORD_HINT =
  'At least 8 characters, and no longer than 72 Latin letters or 36 Cyrillic ones.';

/** The server's own sentences for the same two refusals, so a form and an answer read alike. */
export const PASSWORD_TOO_SHORT = 'The password must be at least 8 characters.';
export const PASSWORD_TOO_LONG = 'The password is too long: at most 72 Latin letters or 36 Cyrillic ones.';

/** What to say about a password that may not be set; null about one that may. */
export function passwordComplaint(password: string): string | null {
  switch (passwordProblem(password)) {
    case 'short':
      return PASSWORD_TOO_SHORT;
    case 'long':
      return PASSWORD_TOO_LONG;
    default:
      return null;
  }
}
