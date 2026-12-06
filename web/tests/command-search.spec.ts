/* The palette finds the settings by what is in them, in every language, and the tip points at where they are. */
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { type Command, rank } from '@/lib/command-search';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

const PALETTE = readFileSync(join(import.meta.dirname, '../src/components/command/palette.tsx'), 'utf8');
const TICKER = readFileSync(join(import.meta.dirname, '../src/components/dashboard/tips-ticker.tsx'), 'utf8');

/** The settings command as the palette builds it, read in one language. */
function settingsIn(dictionary: Record<string, string> | null): Command {
  const t = (key: string) => dictionary?.[key] ?? key;

  return {
    id: 'settings',
    icon: 'sliders',
    label: t('Settings'),
    keywords: `${t('Appearance')} ${t('language, theme, rounding, text size')} appearance settings language theme`,
    run: () => {},
  };
}

describe('the palette', () => {
  it('builds the settings command the way this test reads it', () => {
    expect(PALETTE).toContain("label: t('Settings'),");
    expect(PALETTE).toContain(
      "keywords: `${t('Appearance')} ${t('language, theme, rounding, text size')} appearance settings language theme`,",
    );
  });

  it.each([
    ['Russian', RU, ['настройки', 'настрой', 'язык', 'тема', 'скругл', 'размер', 'внешн']],
    ['Ukrainian', UK, ['налаштування', 'налашт', 'мова', 'заокругл', 'розмір', 'вигляд']],
    ['English', null, ['settings', 'language', 'appearance', 'theme']],
  ] as const)('finds the settings in %s by what is in them', (_, dictionary, queries) => {
    const command = settingsIn(dictionary);

    for (const query of queries) expect(rank(query, command), query).not.toBeNull();
  });

  it('does not find them by a word that is not there', () => {
    expect(rank('выплата', settingsIn(RU))).toBeNull();
    expect(rank('банк', settingsIn(RU))).toBeNull();
  });

  it('ranks a match on a name ahead of one on other words', () => {
    const named: Command = { id: 'x', icon: 'x', label: 'Тема: Ночь', run: () => {} };

    expect(rank('тема', named)!).toBeLessThan(rank('тема', settingsIn(RU))!);
  });
});

describe('the tip about the look', () => {
  it('points at the settings, not at the eye in the header that hides the amounts', () => {
    const tip = [...TICKER.matchAll(/\['🌙', '([^']+)'\]/g)].map((match) => match[1]);

    expect(tip).toHaveLength(1);

    for (const words of [tip[0], RU[tip[0]], UK[tip[0]]]) {
      expect(words).toBeDefined();
      expect(words).not.toMatch(/eye|глаз|ока/i);
    }

    expect(RU[tip[0]]).toContain('Настройк');
    expect(UK[tip[0]]).toContain('Налаштуван');
  });
});
