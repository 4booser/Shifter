import { ALLOWED_CHARS, LOGIN_MAX_LENGTH, LOGIN_MIN_LENGTH } from '@/lib/api/auth';
import { passwordComplaint } from '@/lib/auth/password';
import { signUpNameProblem } from '@/lib/auth/signup-names';

/*
 * What the sign-up form says about each of its fields before anything is
 * sent: the checks SignInService.RegisterAsync makes, one complaint per field, so each
 * can stand under the field it is about.
 *
 * The complaints are dictionary keys, handed to t() by the page.
 */

export type RegisterField = 'first_name' | 'last_name' | 'login' | 'password';

export interface RegisterForm {
  first_name: string;
  last_name: string;
  login: string;
  password: string;
}

/** Each field's complaint, in the order the form shows them; a field that is fine is absent. */
export function registerProblems(form: RegisterForm): Partial<Record<RegisterField, string>> {
  const problems: Partial<Record<RegisterField, string>> = {};

  switch (signUpNameProblem(form.first_name, form.last_name)) {
    case 'first-missing':
      problems.first_name = 'Enter your first name.';
      break;
    case 'first-long':
      problems.first_name = 'At most 60 characters.';
      break;
    case 'last-long':
      problems.last_name = 'At most 60 characters.';
      break;
  }

  if (form.login === '') {
    problems.login = 'Enter a login.';
  } else if (form.login.length < LOGIN_MIN_LENGTH || form.login.length > LOGIN_MAX_LENGTH) {
    problems.login = 'Login must be 4–20 characters.';
  } else if (!ALLOWED_CHARS.test(form.login)) {
    problems.login = 'Only Latin letters, digits and @ . _ -';
  }

  // The same rule a reset and a change of password go by, in the same words.
  const complaint = form.password === '' ? 'Enter a password.' : passwordComplaint(form.password);

  if (complaint !== null) problems.password = complaint;

  return problems;
}
