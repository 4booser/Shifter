/// <reference types="node" />
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { UK } from '@/lib/i18n/uk';
import {
  PASSWORD_MAX_BYTES,
  PASSWORD_MIN_LENGTH,
  PasswordProblem,
  passwordProblem,
  utf8Length,
} from '@/lib/password-rules';
import { PASSWORD_HINT, PASSWORD_TOO_LONG, PASSWORD_TOO_SHORT } from '@/lib/password-words';

/*
 * What a password may be: the cases the server and the site are held to, run
 * through the phone's own alias onto the one TypeScript copy — so a broken
 * alias fails here rather than on a device — and the words the phone says
 * about them.
 */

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
    for (const entry of CASES.cases) {
      const text = password(entry.parts);

      expect(utf8Length(text), entry.name).toBe(new TextEncoder().encode(text).length);
    }
  });
});

describe('the words for it', () => {
  const said = (phrase: string): string[] => [phrase, UK[phrase]];

  it('are in the Ukrainian dictionary', () => {
    for (const phrase of [PASSWORD_HINT, PASSWORD_TOO_SHORT, PASSWORD_TOO_LONG]) {
      expect(UK[phrase], phrase).toBeTypeOf('string');
      expect(UK[phrase]).not.toBe(phrase);
    }
  });

  it('name the bounds the rule has, in both languages', () => {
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
});
