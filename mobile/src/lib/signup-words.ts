import { signUpNameProblem } from '@/lib/signup-names';

/*
 * What the sign-up form says about the names. The rule is shared with the site
 * and held to the server's: a first name is required, a surname is not. These
 * are the phone's sentences about it.
 *
 * Russian, as everywhere in the app: t() finds the Ukrainian.
 */

/** What to say under the names, or null when they may be sent. */
export function namesComplaint(first: string, last: string): string | null {
  switch (signUpNameProblem(first, last)) {
    case 'first-missing':
      return 'Нужно имя. Фамилия — по желанию.';
    case 'first-long':
      return 'Имя — не больше 60 символов.';
    case 'last-long':
      return 'Фамилия — не больше 60 символов.';
    default:
      return null;
  }
}

/** Whether «Создать аккаунт» may be pressed: a login, a password and a first name; the surname is optional. */
export function canSignUp(login: string, password: string, first: string, last: string): boolean {
  return login.trim() !== '' && password !== '' && namesComplaint(first, last) === null;
}
