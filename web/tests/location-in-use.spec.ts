import { describe, expect, it } from 'vitest';

import { inUseQuestion } from '@/components/dashboard/modals/location-delete';
import type { WorkLocation } from '@/lib/calendar/models';
import { nWord } from '@/lib/i18n/plural';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

/**
 * Deleting a place still on shifts asks a second question. It used to put the
 * server's English sentence in front of it — «1 shifts still use this place» —
 * which no dictionary could translate with the number inside.
 */
const place = { id: 7, name: 'Бар' } as WorkLocation;
const templates = [{ location_id: 7 }, { location_id: 7 }, { location_id: 3 }, { location_id: null }];

const words = (lang: 'ru' | 'uk') => {
  const dictionary: Record<string, string> = lang === 'ru' ? RU : UK;

  return { t: (key: string) => dictionary[key] ?? key, n: (count: number, key: string) => nWord(lang, count, key) };
};

describe('the question before a place still on shifts is deleted', () => {
  it('counts the place’s own shifts and bends the word', () => {
    const ru = inUseQuestion(words('ru'), place, templates);

    expect(ru).toContain('2 смены');
    expect(ru).toContain('Открепить эти смены от места и всё равно удалить его?');
    expect(inUseQuestion(words('ru'), place, templates.slice(0, 1))).toContain('1 смена');
    expect(inUseQuestion(words('uk'), place, templates)).toContain('2 зміни');
  });

  it('has no English left in it', () => {
    for (const lang of ['ru', 'uk'] as const) {
      expect(inUseQuestion(words(lang), place, templates)).not.toMatch(/[A-Za-z]/);
      // The shifts the page holds may be behind the server's: then without a number.
      expect(inUseQuestion(words(lang), place, [])).not.toMatch(/[A-Za-z0-9]/);
    }
  });
});
