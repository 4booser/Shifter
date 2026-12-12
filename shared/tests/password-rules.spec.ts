/* What a password may be: the cases the server is held to, run through the one TypeScript copy. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import {
  PASSWORD_MAX_BYTES,
  PASSWORD_MIN_LENGTH,
  PasswordProblem,
  passwordProblem,
  utf8Length,
} from '../auth/password-rules';

interface Cases {
  min_length: number;
  max_bytes: number;
  cases: { name: string; parts: [string, number][]; expect: PasswordProblem | null }[];
}

const CASES: Cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../auth/password-rules.cases.json'), 'utf8'),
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
