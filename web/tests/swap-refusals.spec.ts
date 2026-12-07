/* A swap the server will not make is refused with a code and a sentence, and the site reads every such sentence in the person's language. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { HttpError, apiErrorMessage } from '@/lib/api/http';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

/** Every coded refusal the swaps can answer with, read off the server, so a new one without a phrase fails here. */
const refusals = (): [string, string][] => {
  const source = readFileSync(
    path.join(import.meta.dirname, '..', '..', 'server', 'src', 'Application', 'Features', 'Teams', 'Services', 'SwapService.cs'),
    'utf8',
  );

  const pairs = [...source.matchAll(/"([^"]+)",\s*"(swap\.[a-z]+)"/g)].map((match) => [match[2], match[1]] as [string, string]);

  return [...new Map(pairs).entries()].sort(([a], [b]) => a.localeCompare(b));
};

describe('a refused swap', () => {
  it('finds the codes it checks, the shift held by another swap among them', () => {
    expect(refusals().map(([code]) => code)).toEqual(['swap.answered', 'swap.busy', 'swap.gone', 'swap.past', 'swap.worked']);
  });

  it.each(refusals())('words «%s» in Russian and Ukrainian', (code, sentence) => {
    expect(RU).toHaveProperty([sentence]);
    expect(UK).toHaveProperty([sentence]);
    expect(apiErrorMessage(new HttpError(409, sentence, code, null))).toBe(sentence);
  });
});
