/* What a password may be: the cases the server is held to, run through the one TypeScript copy, and the words this client says about them. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { HttpError, apiErrorMessage } from '@/lib/api/http';
import {
  PASSWORD_HINT,
  PASSWORD_TOO_LONG,
  PASSWORD_TOO_SHORT,
  passwordComplaint,
} from '@/lib/auth/password';
import {
  PASSWORD_MAX_BYTES,
  PASSWORD_MIN_LENGTH,
  PasswordProblem,
  passwordProblem,
  utf8Length,
} from '@/lib/auth/password-rules';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

interface Cases {
  min_length: number;
  max_bytes: number;
  cases: { name: string; parts: [string, number][]; expect: PasswordProblem | null }[];
}

const CASES: Cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/auth/password-rules.cases.json'), 'utf8'),
);

/** A password the way the cases write one: each part a text and how many times it repeats. */
const password = (parts: [string, number][]): string =>
  parts.map(([text, times]) => text.repeat(times)).join('');

describe('what a password may be', () => {
  it('has cases to run, for each answer the rule can give', () => {
    const answers = CASES.cases.map((entry) => entry.expect);

    expect(answers).toContain(null);
    expect(answers).toContain('short');
    expect(answers).toContain('long');
  });

  it.each(CASES.cases.map((entry) => [entry.name, entry] as const))('%s', (_, entry) => {
    expect(passwordProblem(password(entry.parts))).toBe(entry.expect);
  });

  it('has the bounds the server has', () => {
    expect(PASSWORD_MIN_LENGTH).toBe(CASES.min_length);
    expect(PASSWORD_MAX_BYTES).toBe(CASES.max_bytes);
  });

  it('counts bytes the way an encoder does', () => {
    const texts = [
      ...CASES.cases.map((entry) => password(entry.parts)),
      '',
      'aя€😀',
      // Half a pair on its own, at either end and in the middle.
      '\ud83d',
      '\ude00abc',
      'abc\ud83dabc',
      '\ud83d😀',
    ];

    for (const text of texts) {
      expect(utf8Length(text), JSON.stringify(text)).toBe(new TextEncoder().encode(text).length);
    }
  });
});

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
