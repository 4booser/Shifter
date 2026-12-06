import { afterEach, describe, expect, it } from 'vitest';

import { dayLabel, fullDayTitle, longDate, monthShort, shortDate } from '@/lib/calendar';
import { tf, useLang } from '@/lib/i18n';

/**
 * Dates in the language the app is in.
 *
 * The day editor, the year heat map, the bank statement and a handful of cards
 * printed their dates through toLocaleDateString('ru'), so a Ukrainian screen
 * carried Russian months. They now come from the tables in lib/calendar.ts.
 */
afterEach(() => useLang.getState().choose('ru'));

describe('a date', () => {
  it('reads in Russian by default', () => {
    expect(fullDayTitle('2026-12-07')).toBe('Понедельник, 7 декабря');
    expect(longDate('2026-05-01')).toBe('1 мая');
    expect(monthShort(5)).toBe('май');
  });

  it('reads in Ukrainian once Ukrainian is chosen', () => {
    useLang.getState().choose('uk');

    expect(fullDayTitle('2026-12-07')).toBe('Понеділок, 7 грудня');
    expect(fullDayTitle('2026-12-11')).toBe('Пʼятниця, 11 грудня');
    expect(longDate('2026-05-01')).toBe('1 травня');
    expect(monthShort(5)).toBe('тра');
    expect(shortDate('2026-08-28')).toBe('28 сер');
    expect(dayLabel('2026-12-06')).toBe('нд, 6 гру');
  });
});

describe('a phrase with figures in it', () => {
  it('puts each figure where its own language wants it', () => {
    expect(tf('Опубликовано {when}', { when: 'вчера' })).toBe('Опубликовано вчера');

    useLang.getState().choose('uk');

    expect(tf('Смена идёт: {name} с {start}', { name: 'Бар', start: '18:00' })).toBe(
      'Зміна йде: Бар з 18:00',
    );
  });

  it('leaves a hole it was given nothing for as it is', () => {
    expect(tf('Начислено {sum}', {})).toBe('Начислено {sum}');
  });
});
