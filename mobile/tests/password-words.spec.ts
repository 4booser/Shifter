/*
 * The words the phone says about a password, held to the bounds of the one
 * rule. The rule itself and the cases the server is held to run once, in
 * shared/tests/password-rules.spec.ts.
 */
import { describe, expect, it } from 'vitest';

import { UK } from '@/lib/i18n/uk';
import { PASSWORD_MAX_BYTES, PASSWORD_MIN_LENGTH } from '@/lib/password-rules';
import { PASSWORD_HINT, PASSWORD_TOO_LONG, PASSWORD_TOO_SHORT } from '@/lib/password-words';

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
