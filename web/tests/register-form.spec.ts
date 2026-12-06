/* The sign-up form: one rule for the names on every side, a complaint under each field, and a field that says it is wrong. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';

import { Field } from '@/components/ui/field';
import { registerProblems } from '@/lib/auth/register-form';
import {
  NAME_MAX_LENGTH,
  type SignUpNameProblem,
  signUpNameProblem,
  signUpNames,
} from '@/lib/auth/signup-names';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

type Parts = [string, number][] | null;

interface Cases {
  max_length: number;
  cases: {
    name: string;
    first: Parts;
    last: Parts;
    expect: SignUpNameProblem | null;
    first_name?: string;
    last_name?: string | null;
  }[];
}

const CASES: Cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/auth/signup-names.cases.json'), 'utf8'),
);

const text = (parts: Parts): string | null =>
  parts === null ? null : parts.map(([part, times]) => part.repeat(times)).join('');

const filled = { first_name: 'Аня', last_name: 'Ковальчук', login: 'anya2026', password: 'secret123' };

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

describe('what the sign-up form says before anything is sent', () => {
  it('has nothing against a form without a surname, so it can be sent', () => {
    expect(registerProblems({ ...filled, last_name: '' })).toEqual({});
    expect(registerProblems({ ...filled, last_name: '   ' })).toEqual({});
  });

  it('says why a form without a first name cannot be sent, under that field', () => {
    expect(registerProblems({ ...filled, first_name: '  ' })).toEqual({ first_name: 'Enter your first name.' });
  });

  it('says what each empty field needs', () => {
    expect(registerProblems({ first_name: '', last_name: '', login: '', password: '' })).toEqual({
      first_name: 'Enter your first name.',
      login: 'Enter a login.',
      password: 'Enter a password.',
    });
  });

  it('holds the login to the server’s length and letters', () => {
    expect(registerProblems({ ...filled, login: 'ann' }).login).toBe('Login must be 4–20 characters.');
    expect(registerProblems({ ...filled, login: 'a'.repeat(21) }).login).toBe('Login must be 4–20 characters.');
    expect(registerProblems({ ...filled, login: 'аня123' }).login).toBe('Only Latin letters, digits and @ . _ -');
    expect(registerProblems({ ...filled, login: 'anya 1' }).login).toBe('Only Latin letters, digits and @ . _ -');
  });

  it('takes a password of any characters the server takes', () => {
    // The server stopped refusing symbols; a form that still did would turn
    // away passwords the account would have kept.
    expect(registerProblems({ ...filled, password: 'Xk9#mPq2$vL7nR4' })).toEqual({});
    expect(registerProblems({ ...filled, password: 'short' }).password).toBe(
      'The password must be at least 8 characters.',
    );
  });

  it('has every complaint in both languages', () => {
    const complaints = new Set<string>();

    for (const form of [
      { first_name: '', last_name: '', login: '', password: '' },
      { first_name: 'а'.repeat(61), last_name: '', login: 'abc', password: 'short' },
      { first_name: 'Аня', last_name: 'к'.repeat(61), login: 'аня123', password: 'a'.repeat(73) },
    ]) {
      for (const complaint of Object.values(registerProblems(form))) complaints.add(complaint);
    }

    expect(complaints.size).toBeGreaterThanOrEqual(8);
    expect([...complaints].filter((key) => !(key in RU) || !(key in UK))).toEqual([]);
  });
});

describe('a field', () => {
  const render = (error: string | null, hint?: string) =>
    renderToStaticMarkup(
      createElement(Field, {
        label: 'Login',
        hint,
        error,
        required: true,
        children: (control) => createElement('input', { ...control, className: 'field-input' }),
      }),
    );

  const attribute = (html: string, element: string, name: string): string | null =>
    new RegExp(`<${element}[^>]*\\s${name}="([^"]*)"`).exec(html)?.[1] ?? null;

  it('is named by a label tied to the control', () => {
    const html = render(null);

    expect(attribute(html, 'label', 'for')).toBe(attribute(html, 'input', 'id'));
    expect(html).toContain('>Login</label>');
  });

  it('is not marked wrong while there is nothing to say', () => {
    const html = render(null);

    expect(attribute(html, 'input', 'aria-invalid')).toBeNull();
    expect(attribute(html, 'input', 'aria-describedby')).toBeNull();
    expect(attribute(html, 'input', 'aria-required')).toBe('true');
  });

  it('marks the control wrong and points it at the words under it', () => {
    const html = render('Enter your login.', '4–20 characters');
    const described = attribute(html, 'input', 'aria-describedby')!.split(' ');

    expect(attribute(html, 'input', 'aria-invalid')).toBe('true');
    expect(described).toHaveLength(2);

    // The error first, so it is what a screen reader says straight after the name.
    expect(html).toContain(`id="${described[0]}" class="field-error mt-1 block">Enter your login.</span>`);
    expect(html).toContain(`id="${described[1]}" class="field-hint mt-1 block">4–20 characters</span>`);
  });
});
