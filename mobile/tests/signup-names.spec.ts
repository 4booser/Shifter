/// <reference types="node" />
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { UK } from '@/lib/i18n/uk';
import { NAME_MAX_LENGTH, signUpNameProblem, signUpNames } from '@/lib/signup-names';
import { canSignUp, namesComplaint } from '@/lib/signup-words';

/*
 * The names an account is signed up with: the cases the server and the site
 * are held to, run through the phone's own alias onto the one TypeScript copy,
 * and what the phone's form does with them.
 */

type Parts = [string, number][] | null;

interface Cases {
  max_length: number;
  cases: { name: string; first: Parts; last: Parts; expect: string | null; first_name?: string; last_name?: string | null }[];
}

const CASES: Cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/auth/signup-names.cases.json'), 'utf8'),
);

const text = (parts: Parts): string | null =>
  parts === null ? null : parts.map(([part, times]) => part.repeat(times)).join('');

describe('the names an account is signed up with', () => {
  it('reads the bound the server reads', () => {
    expect(NAME_MAX_LENGTH).toBe(CASES.max_length);
  });

  it.each(CASES.cases.map((entry) => [entry.name, entry] as const))('%s', (_, entry) => {
    const first = text(entry.first);
    const last = text(entry.last);

    expect(signUpNameProblem(first, last)).toBe(entry.expect);

    if (entry.expect !== null) return;

    const names = signUpNames(first ?? '', last);

    if ('first_name' in entry) expect(names.first_name).toBe(entry.first_name);
    if ('last_name' in entry) expect(names.last_name).toBe(entry.last_name);
  });
});

describe('the sign-up form', () => {
  it('may be sent without a surname, which goes as none rather than a made-up one', () => {
    expect(canSignUp('anya2026', 'secret123', 'Аня', '')).toBe(true);
    expect(signUpNames('Аня', '')).toEqual({ first_name: 'Аня', last_name: null });
  });

  it('may not be sent without a first name, and says why', () => {
    expect(canSignUp('anya2026', 'secret123', '  ', 'Ковальчук')).toBe(false);
    expect(namesComplaint('', 'Ковальчук')).toBe('Нужно имя. Фамилия — по желанию.');
  });

  it('needs a login and a password as before', () => {
    expect(canSignUp('', 'secret123', 'Аня', '')).toBe(false);
    expect(canSignUp('anya2026', '', 'Аня', '')).toBe(false);
  });

  it('says every complaint in Ukrainian too', () => {
    const complaints = [
      namesComplaint('', ''),
      namesComplaint('а'.repeat(61), ''),
      namesComplaint('Аня', 'к'.repeat(61)),
    ];

    for (const complaint of complaints) {
      expect(complaint).not.toBeNull();
      expect(UK[complaint!]).toBeDefined();
    }
  });
});
