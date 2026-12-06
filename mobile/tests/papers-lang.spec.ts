import { describe, expect, it } from 'vitest';

import { accountantCsvPath, incomePdfPath } from '@/lib/papers-path';

/**
 * The papers in the reader's language.
 *
 * The phone asked for a Ukrainian statement with «ua» from the settings, with
 * a hard «ru» from the report screen and with no language at all for the CSV;
 * the server reads «uk», so every one of them came back in Russian.
 */
describe('the language of the papers', () => {
  const range = { from: '2026-11-01', to: '2026-11-30' };
  const lang = (path: string) => new URL(path, 'https://x').searchParams.get('lang');

  it('is asked for by the code the server reads', () => {
    expect(lang(incomePdfPath('uk', range))).toBe('uk');
    expect(lang(incomePdfPath('ru', range))).toBe('ru');
  });

  it('is asked for on the accountant’s CSV too', () => {
    expect(lang(accountantCsvPath('uk', range))).toBe('uk');
    expect(lang(accountantCsvPath('ru', range))).toBe('ru');
  });
});
