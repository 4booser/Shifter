import { describe, expect, it } from 'vitest';

import { baselineFor, comparableUpTo, previousWindow } from '@/lib/calendar/comparison';
import { monthBounds, weekBounds } from '@/lib/calendar/calendar-date';
import { CalendarDayData, DaysResponse, EMPTY_SUMMARY } from '@/lib/calendar/models';

function day(date: string, earned: number, hours: number, tips: number | null = null): CalendarDayData {
  return {
    date,
    shifts: [],
    sales: [],
    tips,
    tips_cash: null,
    tip_pool: null,
    tip_out: 0,
    deductions: 0,
    note: null,
    colour: null,
    below_floor: false,
    hours,
    earned,
    planned: 0,
  };
}

function range(days: CalendarDayData[], totals: Partial<DaysResponse>): DaysResponse {
  return { ...EMPTY_SUMMARY, days, ...totals };
}

describe('the window a summary is set against', () => {
  it('is the calendar month before, not the same number of days back', () => {
    // Thirty-one days before March is the 29th of January to the 28th of February.
    expect(previousWindow('month', '2026-03-01', '2026-03-31')).toEqual({ from: '2026-02-01', to: '2026-02-28' });
    expect(previousWindow('previous', '2026-01-01', '2026-01-31')).toEqual({ from: '2025-12-01', to: '2025-12-31' });
  });

  it('is the week before a week', () => {
    expect(previousWindow('week', '2026-12-07', '2026-12-13')).toEqual({ from: '2026-11-30', to: '2026-12-06' });
  });

  it('cuts a running month at the same date of the month before', () => {
    const current = monthBounds('2026-12-03');
    const before = previousWindow('month', current.from, current.to);

    expect(comparableUpTo('month', current, before, '2026-12-03')).toBe('2026-11-03');
  });

  it('cuts a running week at the same weekday of the week before', () => {
    // A Wednesday: Monday to Wednesday of last week.
    const current = weekBounds('2026-12-09');
    const before = previousWindow('week', current.from, current.to);

    expect(comparableUpTo('week', current, before, '2026-12-09')).toBe('2026-12-02');
  });

  it('takes all of a shorter month once the date runs past its end', () => {
    const march = monthBounds('2026-03-30');
    const february = previousWindow('month', march.from, march.to);

    expect(comparableUpTo('month', march, february, '2026-03-30')).toBe('2026-02-28');
    expect(comparableUpTo('month', march, february, '2026-03-28')).toBe('2026-02-28');
    expect(comparableUpTo('month', march, february, '2026-03-27')).toBe('2026-02-27');
  });

  it('still reads the days on the 31st, which is not over until midnight', () => {
    const may = monthBounds('2026-05-31');

    expect(comparableUpTo('month', may, previousWindow('month', may.from, may.to), '2026-05-31')).toBe('2026-04-30');
  });

  it('takes all of April’s days on the 30th of May', () => {
    const may = monthBounds('2026-05-30');

    expect(comparableUpTo('month', may, previousWindow('month', may.from, may.to), '2026-05-30')).toBe('2026-04-30');
  });

  it('cuts «last month» the same way when it is the month still running', () => {
    // The calendar turned to January on the 3rd of December: «Last month» is
    // December, three days old, and is set against the 1st to the 3rd of November.
    const december = monthBounds('2026-12-01');
    const november = previousWindow('previous', december.from, december.to);

    expect(comparableUpTo('previous', december, november, '2026-12-03')).toBe('2026-11-03');
  });

  it('compares a finished period whole with whole', () => {
    const november = monthBounds('2026-11-01');
    const october = previousWindow('month', november.from, november.to);

    expect(comparableUpTo('month', november, october, '2026-12-03')).toBeNull();
    expect(comparableUpTo('previous', november, october, '2026-12-03')).toBeNull();
  });
});

describe('the baseline', () => {
  const november = range(
    [day('2026-11-01', 1000, 8, 100), day('2026-11-02', 1000, 8), day('2026-11-03', 1000, 8, 50), day('2026-11-20', 9000, 72, 900)],
    { hours: 96, tips_earned: 1050, total_earned: 12_000 },
  );

  it('is the same stretch of last month while this one runs', () => {
    // On the 3rd, three days of December against the 1st to the 3rd of
    // November: the arrow says what the day's summary says.
    expect(baselineFor(november, '2026-11-03')).toEqual({ hours: 24, tips_earned: 150, total_earned: 3000 });
  });

  it('is the whole of it otherwise, which the month’s forecast still reads', () => {
    expect(baselineFor(november, null)).toEqual({ hours: 96, tips_earned: 1050, total_earned: 12_000 });
  });
});
