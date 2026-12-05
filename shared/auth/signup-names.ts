/*
 * The names an account is signed up with. One copy, read by the web and by
 * the phone, so a form refuses what the server refuses and nothing else.
 *
 * Only the first name is required. A surname is somebody's own business: the
 * profile form and Google sign-in already store a blank one as nothing, and
 * sign-up says the same. Whatever is given is trimmed and held to the length
 * the profile holds it to.
 *
 * The server carries the same rule in AccountRules.SignUpNames, and all three
 * are held to shared/auth/signup-names.cases.json.
 */

/** The longest name, first or last, after trimming. */
export const NAME_MAX_LENGTH = 60;

/** What is wrong with the names, in the words the shared cases use. */
export type SignUpNameProblem = 'first-missing' | 'first-long' | 'last-long';

/** The names as the account will hold them: trimmed, and a blank surname as null. */
export interface SignUpNames {
  first_name: string;
  last_name: string | null;
}

/** The first thing wrong with these names, or null when they may be sent. */
export function signUpNameProblem(first: string | null | undefined, last: string | null | undefined): SignUpNameProblem | null {
  const firstName = (first ?? '').trim();
  const lastName = (last ?? '').trim();

  if (firstName === '') return 'first-missing';
  if (firstName.length > NAME_MAX_LENGTH) return 'first-long';
  if (lastName.length > NAME_MAX_LENGTH) return 'last-long';

  return null;
}

/** The names to send. Call it once signUpNameProblem has nothing to say. */
export function signUpNames(first: string, last: string | null | undefined): SignUpNames {
  const lastName = (last ?? '').trim();

  return { first_name: first.trim(), last_name: lastName === '' ? null : lastName };
}
