import { readFileSync, readdirSync } from 'node:fs';
import { join, relative } from 'node:path';

import { describe, expect, it } from 'vitest';

import { UK as PHONE } from '../../mobile/src/lib/i18n/uk';
import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';
import { RU_COMMON, UK_COMMON } from '@/lib/i18n/uk-common';

/*
 * One Ukrainian for the two clients.
 *
 * The site keys its dictionaries on English and the phone keys its one on
 * Russian, and both are kept that way on purpose: each falls back to readable
 * text. What they share is the Russian, so a phrase both of them say is found
 * as a value of the site's Russian dictionary and a key of the phone's
 * Ukrainian one, and its Ukrainian has to be the same on both sides. The same
 * screen used to be «Спільні чайові» in a browser and «Спільна каса» on a
 * phone.
 */

/**
 * Russian phrases the two clients translate differently on purpose, and why.
 * A phrase is here only while it still differs: the last test fails on an
 * entry nobody needs any more.
 */
const APART: Record<string, string> = {
  'Нет': 'an answer on the phone («Ні»), an absence on the site («Немає»)',
  'с': 'a unit of seconds on the phone, «from» and «since» on the site',
  'час': 'an abbreviation beside a figure on the phone, an hour in a sentence on the site',
  'раз': 'a word after a figure on the phone, «times» in a plural on the site',
  'и': 'the conjunction the sentence around it takes: «і» on the phone, «та» in the site’s lists',
  'Дата': 'a column heading that says what goes in it on the phone, a plain label on the site',
  'Оплата': 'a column heading that says what goes in it on the phone, a plain label on the site',
};

/*
 * Russian in shared/ that is not a phrase to show, and why. Every other
 * Russian string there is data a client draws, and belongs in the table.
 */
const NOT_SHOWN: { file: string; why: string; only?: string[] }[] = [
  { file: 'mono/mono-demo.ts', why: 'the example account’s statement, written as a bank prints it' },
  { file: 'mono/mono-export.ts', why: 'the columns of the exported statement file' },
  { file: 'roster/roster-rules.ts', why: 'the venue line carries its own Russian and Ukrainian' },
  {
    file: 'mono/mono-work.ts',
    why: 'word stems a cash top-up is recognised by',
    only: ['попов', 'готів', 'готов', 'внесен'],
  },
];

/** Code without its comments, whose Russian is an example to a reader. */
const withoutComments = (source: string): string =>
  source.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|\s)\/\/.*$/gm, '$1');

/** Every quoted Russian string in shared/, outside its specs, by file. */
const russianInShared = (): { file: string; text: string }[] => {
  const root = join(__dirname, '../../shared');

  return readdirSync(root, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile() && entry.name.endsWith('.ts'))
    .map((entry) => relative(root, join(entry.parentPath, entry.name)))
    // The specs, and the table itself, which is Ukrainian beside the Russian.
    .filter((file) => !file.startsWith('tests') && !file.includes('node_modules') && file !== join('i18n', 'uk-common.ts'))
    .flatMap((file) =>
      [...withoutComments(readFileSync(join(root, file), 'utf8')).matchAll(/'((?:[^'\\\n]|\\.)*)'|"((?:[^"\\\n]|\\.)*)"/g)]
        .map((match) => match[1] ?? match[2])
        .filter((text) => /[а-яА-ЯёЁ]/.test(text))
        .map((text) => ({ file, text })),
    );
};

/** Each Russian phrase both clients say, with every way the site says it. */
const shared = (): Map<string, { key: string; uk: string | undefined }[]> => {
  const found = new Map<string, { key: string; uk: string | undefined }[]>();

  for (const [key, russian] of Object.entries(RU)) {
    if (PHONE[russian] === undefined) continue;

    found.set(russian, [...(found.get(russian) ?? []), { key, uk: UK[key] }]);
  }

  return found;
};

/** The keys a dictionary's own source writes, before anything is spread into it. */
const writtenKeys = (file: string): string[] =>
  [...readFileSync(file, 'utf8').matchAll(/^\s*'((?:[^'\\]|\\.)*)'\s*:/gm)].map((match) =>
    match[1].replace(/\\'/g, "'"),
  );

describe('the Ukrainian of the site and of the phone', () => {
  it('has enough in common to compare', () => {
    expect(shared().size).toBeGreaterThan(400);
  });

  it('says a phrase both clients say the same way', () => {
    const apart: string[] = [];

    for (const [russian, ways] of shared()) {
      if (russian in APART) continue;

      for (const { key, uk } of ways) {
        if (uk !== PHONE[russian]) apart.push(`${russian}: phone «${PHONE[russian]}», site ${key} «${uk}»`);
      }
    }

    expect(apart).toEqual([]);
  });

  it('lists as apart only phrases that still are', () => {
    const together = Object.keys(APART).filter((russian) => {
      const ways = shared().get(russian);

      return ways === undefined || ways.every(({ uk }) => uk === PHONE[russian]);
    });

    expect(together).toEqual([]);
  });

  it('translates what shared/ writes from the one table', () => {
    for (const [russian, uk] of Object.entries(UK_COMMON)) {
      expect(UK[russian], russian).toBe(uk);
      expect(RU[russian], russian).toBe(RU_COMMON[russian]);
      expect(RU_COMMON[russian], russian).toBe(russian);
      expect(PHONE[russian], russian).toBe(uk);
    }
  });

  it('has every Russian word shared/ writes, or knows why not', () => {
    const missing = russianInShared().filter(({ file, text }) => {
      if (text in UK_COMMON) return false;

      const known = NOT_SHOWN.find((entry) => entry.file === file);

      return known === undefined || (known.only !== undefined && !known.only.includes(text));
    });

    expect(missing.map(({ file, text }) => `${file}: ${text}`)).toEqual([]);
    expect(russianInShared().length).toBeGreaterThan(30);
  });

  it('never writes a phrase of the shared table again in a client', () => {
    // A repeat would win over the spread and quietly translate it a second way.
    const files = [
      join(__dirname, '../src/lib/i18n/dictionaries.ru.ts'),
      join(__dirname, '../src/lib/i18n/dictionaries.uk.ts'),
      join(__dirname, '../../mobile/src/lib/i18n/uk.ts'),
    ];
    const again = files.flatMap((file) =>
      writtenKeys(file)
        .filter((key) => key in UK_COMMON)
        .map((key) => `${relative(join(__dirname, '../..'), file)}: ${key}`),
    );

    expect(again).toEqual([]);
  });
});
