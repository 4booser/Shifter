import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { GIG_CATEGORIES } from '../src/lib/api/gigs';
import { pluralWord } from '../src/lib/i18n/plural';
import RU from '../src/components/landing/words.ru';
import UK from '../src/components/landing/words.uk';

/**
 * The landing carries its own two small dictionaries instead of the app's
 * (see words.tsx), so the app's dictionary check does not see it: a phrase
 * written in the page and missing here would be shown in English to both
 * languages with nothing failing.
 */
const FILES = ['landing.tsx', 'demos.tsx', 'toys.tsx'];
const source = (file: string) =>
  readFileSync(join(__dirname, '../src/components/landing', file), 'utf8');

/** Names that read the same in every language and are left as they are. */
const AS_IS = new Set(['Telegram', 'Instagram', 'Bar Dym']);

function phrases(text: string): string[] {
  const found = [
    // Said in place: say('…').
    ...[...text.matchAll(/\bsay\('((?:[^'\\]|\\.)*)'\)/g)].map((m) => m[1]),
    ...[...text.matchAll(/\bsay\("((?:[^"\\]|\\.)*)"\)/g)].map((m) => m[1]),
    // Said later from a table: { label: '…' }, { title: '…' } and the like.
    ...[...text.matchAll(/\b(?:name|label|hint|title|venue|per|day): '((?:[^'\\]|\\.)*)'/g)].map((m) => m[1]),
  ];

  return found.map((phrase) => phrase.replace(/\\'/g, "'")).filter((phrase) => !AS_IS.has(phrase));
}

describe('the landing words', () => {
  it('has the same phrases in Russian and Ukrainian', () => {
    expect(Object.keys(UK).sort()).toEqual(Object.keys(RU).sort());
  });

  it.each(FILES)('has every phrase %s says, in both languages', (file) => {
    const missing = phrases(source(file)).filter((phrase) => !(phrase in RU) || !(phrase in UK));

    expect(missing).toEqual([]);
  });

  it('names every trade on the ribbon in both languages', () => {
    const missing = GIG_CATEGORIES.map((trade) => trade.label).filter((label) => !(label in RU) || !(label in UK));

    expect(missing).toEqual([]);
  });

  it('says the receipt and the week of the stretch demo in both languages', () => {
    const toys = source('toys.tsx');
    const receipt = [...toys.slice(toys.indexOf('const LINES')).matchAll(/^\s*\[(['"])(.*?)\1, /gm)]
      .map((m) => m[2])
      .filter((line) => !/^-+$/.test(line));
    const demos = source('demos.tsx');
    const week = /STRETCH_DAYS = \[([^\]]+)\]/.exec(demos)![1].match(/'[^']+'/g)!.map((day) => day.slice(1, -1));

    expect(receipt.length).toBeGreaterThan(5);
    expect(week).toHaveLength(7);
    expect([...receipt, ...week].filter((phrase) => !(phrase in RU) || !(phrase in UK))).toEqual([]);
  });

  it('bends every counted word in both languages', () => {
    const keys = FILES.flatMap((file) =>
      [...source(file).matchAll(/\bword\([^,]+, '([^']+)'\)/g)].map((m) => m[1]),
    );

    expect(keys.length).toBeGreaterThan(0);
    for (const key of keys) {
      expect(pluralWord('ru', key, 5), key).not.toBe(key);
      expect(pluralWord('uk', key, 5), key).not.toBe(key);
    }
  });

  it('keeps Cyrillic out of the page itself, so no phrase is fixed to one language', () => {
    for (const file of FILES) {
      const lines = source(file)
        .split('\n')
        // The language switch names each language in itself, on purpose.
        .filter((line) => /[А-Яа-яЁёІіЇїЄєҐґ]/.test(line) && !/ENDONYMS|^\s*(ru|uk): '/.test(line));

      expect(lines, file).toEqual([]);
    }
  });

  it('translates into the right language', () => {
    expect(RU['Sign in']).toBe('Войти');
    expect(UK['Sign in']).toBe('Увійти');
    // Nothing Russian slipped into the Ukrainian side.
    expect(Object.values(UK).filter((value) => /[ыэъё]/i.test(value))).toEqual([]);
  });

  it('promises of the phone app only what it has', () => {
    // The phone speaks Russian and Ukrainian, not English, and is not in the
    // stores yet: «full parity with the web» was not true of it.
    const said = [
      ...FILES.map(source),
      readFileSync(join(__dirname, '../src/components/dashboard/tips-ticker.tsx'), 'utf8'),
      ...Object.values(RU),
      ...Object.values(UK),
    ].join('\n');

    expect(said).not.toMatch(/parity|паритет/i);
  });
});
