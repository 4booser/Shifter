/*
 * The words this client says about a password, held to the bounds of the one
 * rule. The rule itself and the cases the server is held to run once, in
 * shared/tests/password-rules.spec.ts.
 */
import { describe, expect, it } from 'vitest';

import { HttpError, apiErrorMessage } from '@/lib/api/http';
import {
  PASSWORD_HINT,
  PASSWORD_TOO_LONG,
  PASSWORD_TOO_SHORT,
  passwordComplaint,
} from '@/lib/auth/password';
import { PASSWORD_MAX_BYTES, PASSWORD_MIN_LENGTH } from '@/lib/auth/password-rules';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

describe('the words for it', () => {
  const said = (phrase: string): string[] => [phrase, RU[phrase], UK[phrase]];

  it('are in both dictionaries', () => {
    for (const phrase of [PASSWORD_HINT, PASSWORD_TOO_SHORT, PASSWORD_TOO_LONG]) {
      expect(RU[phrase], phrase).toBeTypeOf('string');
      expect(UK[phrase], phrase).toBeTypeOf('string');
    }
  });

  it('name the bounds the rule has, in every language', () => {
    // As a number of its own: «72» does not name a seven.
    const names = (sentence: string, bound: number): boolean =>
      new RegExp(`(^|\\D)${bound}(\\D|$)`).test(sentence);

    const least = PASSWORD_MIN_LENGTH;
    const latin = PASSWORD_MAX_BYTES;
    // A Cyrillic letter is two bytes.
    const cyrillic = PASSWORD_MAX_BYTES / 2;

    for (const hint of said(PASSWORD_HINT)) {
      expect(names(hint, least), hint).toBe(true);
      expect(names(hint, latin), hint).toBe(true);
      expect(names(hint, cyrillic), hint).toBe(true);
    }

    for (const short of said(PASSWORD_TOO_SHORT)) expect(names(short, least), short).toBe(true);

    for (const long of said(PASSWORD_TOO_LONG)) {
      expect(names(long, latin), long).toBe(true);
      expect(names(long, cyrillic), long).toBe(true);
    }
  });

  it('are chosen by what the rule finds', () => {
    expect(passwordComplaint('a'.repeat(PASSWORD_MIN_LENGTH - 1))).toBe(PASSWORD_TOO_SHORT);
    expect(passwordComplaint('a'.repeat(PASSWORD_MAX_BYTES + 1))).toBe(PASSWORD_TOO_LONG);
    expect(passwordComplaint('я'.repeat(PASSWORD_MAX_BYTES / 2 + 1))).toBe(PASSWORD_TOO_LONG);
    expect(passwordComplaint('Мой новый пароль 2026!')).toBeNull();
  });

  it('are the ones said when the server refuses under the same name', () => {
    // The server's own sentence is beside the point: the name picks the words.
    expect(apiErrorMessage(new HttpError(400, 'Anything.', 'auth.password.short'))).toBe(PASSWORD_TOO_SHORT);
    expect(apiErrorMessage(new HttpError(400, 'Anything.', 'auth.password.long'))).toBe(PASSWORD_TOO_LONG);
  });
});
