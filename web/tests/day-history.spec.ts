import { describe, expect, it } from 'vitest';

import { historySource } from '@/lib/calendar/day-history';
import RU from '@/lib/i18n/dictionaries.ru';
import UK from '@/lib/i18n/dictionaries.uk';

/** The day's history names who wrote each line, in the reader's words rather than the server's code. */
describe('who wrote a line of the day', () => {
  const ru = (key: string) => RU[key] ?? key;
  const uk = (key: string) => UK[key] ?? key;

  it('says a day put back from the person’s file was restored, not typed in', () => {
    expect(historySource('restore-records', ru)).toBe('восстановлено из файла');
    expect(historySource('restore-records', uk)).toBe('відновлено з файлу');
  });

  it('keeps the words it had for every other writer', () => {
    expect(['app', 'webhook', 'assignment', 'auto'].map((source) => historySource(source, ru))).toEqual([
      'вы',
      'вебхук',
      'доска графика',
      'график',
    ]);
  });

  it('shows a code it has no words for as it came', () => {
    expect(historySource('something-new', ru)).toBe('something-new');
  });
});
