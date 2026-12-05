/// <reference types="node" />
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { UK } from '@/lib/i18n/uk';

const REPO = join(import.meta.dirname, '..', '..');
const read = (...path: string[]) => readFileSync(join(REPO, ...path), 'utf8');

/** The phrases the phone words a coded refusal with, read off its own table. */
const coded = (): Record<string, string> => {
  const api = read('mobile', 'src', 'lib', 'api.ts');
  const table = api.slice(api.indexOf('const CODED'), api.indexOf('};', api.indexOf('const CODED')));

  return Object.fromEntries(
    [...table.matchAll(/'([a-z]+(?:\.[a-z]+)+)':\s*'([^']+)'/g)].map((match) => [match[1], match[2]]),
  );
};

/** The currency codes a place is refused with, read off the server, so a new one without a phrase fails here. */
const refusals = (): string[] => {
  const source = read('server', 'src', 'Application', 'Features', 'business', 'Services', 'LocationHandler.cs');

  return [...new Set([...source.matchAll(/"(currency\.[a-z]+)"/g)].map((match) => match[1]))].sort();
};

describe('a refused currency reads in the person’s language', () => {
  it('finds the codes it checks', () => {
    expect(refusals()).toEqual(['currency.format', 'currency.unknown']);
  });

  it.each(refusals())('words «%s» in Russian and in Ukrainian', (code) => {
    const phrase = coded()[code];

    expect(phrase).toBeTruthy();
    expect(UK).toHaveProperty([phrase]);
  });
});
