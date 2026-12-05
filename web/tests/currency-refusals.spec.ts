/* A currency the server will not take is refused with a code, and every code it can send reads in the person's language. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { CODED, HttpError, apiErrorMessage } from '@/lib/api/http';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

/** The currency codes the place handler refuses with, read off the server, so a new one without a phrase fails here. */
const refusals = (): string[] => {
  const source = readFileSync(
    path.join(import.meta.dirname, '..', '..', 'server', 'src', 'Application', 'Features', 'business', 'Services', 'LocationHandler.cs'),
    'utf8',
  );

  return [...new Set([...source.matchAll(/"(currency\.[a-z]+)"/g)].map((match) => match[1]))].sort();
};

describe('a refused currency', () => {
  it('finds the codes it checks', () => {
    expect(refusals()).toEqual(['currency.format', 'currency.unknown']);
  });

  it.each(refusals())('words «%s» in English, Russian and Ukrainian', (code) => {
    const phrase = CODED[code];

    expect(phrase).toBeTruthy();
    expect(RU).toHaveProperty([phrase]);
    expect(UK).toHaveProperty([phrase]);
    expect(apiErrorMessage(new HttpError(400, 'Currency must be an ISO 4217 code such as EUR.', code, null))).toBe(phrase);
  });
});
