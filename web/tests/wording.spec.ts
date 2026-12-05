/* The interface's Russian and Ukrainian: no «смен(ы)» stand-ins for a bent word, and one form of address. */
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

const PAYOUTS = readFileSync(join(import.meta.dirname, '../src/app/payouts/page.tsx'), 'utf8');
const ACCOUNT = readFileSync(join(import.meta.dirname, '../src/app/account/page.tsx'), 'utf8');

describe('the dictionaries', () => {
  it.each([
    ['Russian', RU],
    ['Ukrainian', UK],
  ] as const)('have no bracketed endings in %s', (_, dictionary) => {
    // «1 смен(ы)», «Взят(а)»: a word left for the reader to bend. A count is
    // bent with nWord; anything else is said in a form that needs no ending.
    const bracketed = Object.values(dictionary).filter((value) => /[а-яіїєґ]\([а-яіїєґ]{1,3}\)/i.test(value));

    expect(bracketed).toEqual([]);
  });
});

describe('dates inside a sentence', () => {
  it('say «member since» with the day, so the month is in the genitive', () => {
    // Intl gives «декабрь 2026 г.» for a month and a year alone, and
    // «1 декабря 2026 г.» once there is a day.
    expect(ACCOUNT).toMatch(/memberSince[\s\S]{0,300}day: 'numeric', month: 'long', year: 'numeric'/);
    expect(new Intl.DateTimeFormat('ru', { day: 'numeric', month: 'long', year: 'numeric' }).format(new Date(2026, 11, 1))).toBe(
      '1 декабря 2026 г.',
    );
    expect(new Intl.DateTimeFormat('uk', { day: 'numeric', month: 'long', year: 'numeric' }).format(new Date(2026, 11, 1))).toBe(
      '1 грудня 2026 р.',
    );
  });

  it('end a sentence on an abbreviated month with one full stop', () => {
    expect(PAYOUTS).toContain('sentenceEnd(label(shortfall.since))');
    expect(PAYOUTS).not.toMatch(/label\(shortfall\.since\)\}\./);
  });
});

describe('the form of address', () => {
  /*
   * The interface says «вы» / «ви»: it did in some 140 strings and «ты» in 28,
   * the account page and the year among them. The one exception is a line the
   * person sends to a friend in their own voice, where «ты» is theirs to use.
   */
  const IN_THEIR_OWN_VOICE = ['Shifter counts my shifts and my money. Try it:'];

  const NOT_A_VERB = new Set(['лишь', 'лиш', 'малыш']);

  const RU_THOU =
    /(?<![а-яё])(ты|тебя|тебе|тобой|твой|твоя|твоё|твое|твои|твоего|твоей|твоих|твоим|твоими|твою|твоему|[а-яё]+(?:ешь|ёшь|ишь))(?![а-яё])/giu;
  const UK_THOU =
    /(?<![а-яіїєґ'’])(ти|тебе|тобі|тобою|твій|твоя|твоє|твої|твого|твоєї|твоїх|твоїм|твоїми|твою|твоєму|[а-яіїєґ'’]+(?:єш|иш))(?![а-яіїєґ'’])/giu;

  const thou = (dictionary: Record<string, string>, pattern: RegExp) =>
    Object.entries(dictionary)
      .filter(([key]) => !IN_THEIR_OWN_VOICE.includes(key))
      .flatMap(([key, value]) =>
        [...value.matchAll(pattern)]
          .map((match) => match[1].toLowerCase())
          .filter((word) => !NOT_A_VERB.has(word))
          .map((word) => `${word} — ${key}`),
      );

  it('is «вы» in Russian', () => {
    expect(thou(RU, RU_THOU)).toEqual([]);
  });

  it('is «ви» in Ukrainian', () => {
    expect(thou(UK, UK_THOU)).toEqual([]);
  });

  it('catches what it is there to catch', () => {
    expect(thou({ a: 'Тебе должны', b: 'Ты входишь через Google' }, RU_THOU)).toHaveLength(3);
    expect(thou({ a: 'Тобі винні', b: 'Це бачиш лише ти' }, UK_THOU)).toHaveLength(3);
  });
});
