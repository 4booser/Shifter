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

/**
 * The codes an answer to a swap or an offer to cover can be refused with,
 * read off the server itself, so a code added there without a phrase here
 * fails this test instead of reaching somebody's screen in English.
 */
const refusals = (): string[] => {
  const swaps = read('server', 'src', 'Application', 'Features', 'Teams', 'Services', 'SwapService.cs');
  const teams = read('server', 'src', 'Application', 'Features', 'Teams', 'Services', 'TeamHandlers.cs');

  return [
    ...[...swaps.matchAll(/new\(\s*"[^"]+",\s*"([a-z.]+)"\)/g)].map((match) => match[1]),
    ...[...teams.matchAll(/LeftCode\s*=\s*"([a-z.]+)"/g)].map((match) => match[1]),
  ];
};

describe('a refused answer reads in the person’s language', () => {
  it('finds the codes it checks', () => {
    expect(refusals()).toEqual(
      expect.arrayContaining(['swap.answered', 'swap.worked', 'swap.past', 'swap.gone', 'team.left']),
    );
  });

  it.each(refusals())('words «%s» in Russian and in Ukrainian', (code) => {
    const phrase = coded()[code];

    expect(phrase).toBeTruthy();
    expect(UK).toHaveProperty([phrase]);
  });
});
