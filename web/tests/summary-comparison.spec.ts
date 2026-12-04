import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { calendarApi } from '@/lib/api/calendar';
import { comparableUpTo, previousWindow } from '@/lib/calendar/comparison';
import { monthBounds, weekBounds } from '@/lib/calendar/calendar-date';
import { CalendarDayData, DaysResponse, EMPTY_SUMMARY } from '@/lib/calendar/models';
import { loadSummary, useCalendar } from '@/lib/store/calendar';

vi.mock('@/lib/api/calendar', () => ({
  calendarApi: {
    days: vi.fn(),
    payouts: vi.fn(),
  },
}));

const api = vi.mocked(calendarApi);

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
  // A month on a 9 000 salary: the wage is in each range's total and in none
  // of its days, which show the tips alone.
  const november = range(
    [day('2026-11-01', 100, 8, 100), day('2026-11-02', 0, 8), day('2026-11-03', 50, 8, 50), day('2026-11-20', 900, 72, 900)],
    { hours: 96, tips_earned: 1050, total_earned: 10_050 },
  );
  // The same three days asked for as a range: three of the twelve shifts, so
  // a quarter of the wage.
  const novemberToThe3rd = range(november.days.slice(0, 3), { hours: 24, tips_earned: 150, total_earned: 2400 });

  const answers: Record<string, DaysResponse> = {
    '2026-11-01..2026-11-30': november,
    '2026-11-01..2026-11-03': novemberToThe3rd,
  };

  beforeEach(() => {
    vi.clearAllMocks();
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 11, 3, 12));

    api.days.mockImplementation(async (from: string, to: string) => answers[`${from}..${to}`] ?? EMPTY_SUMMARY);
    api.payouts.mockResolvedValue([]);
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('is the same stretch of last month while this one runs, salary and all', async () => {
    // On the 3rd, three days of December against the 1st to the 3rd of
    // November, read as a range: summed from the days it left the wage out
    // while this month's total had it in, and the arrow grew by a salary.
    useCalendar.setState({ month: { year: 2026, month: 12 }, summaryPeriod: 'month' });

    await loadSummary();

    expect(api.days).toHaveBeenCalledWith('2026-11-01', '2026-11-03');
    expect(useCalendar.getState().previousBaseline).toEqual({ hours: 24, tips_earned: 150, total_earned: 2400 });
    // The month's forecast still reads all of last month.
    expect(useCalendar.getState().previousSummary).toBe(november);
  });

  it('is Monday to the same weekday of last week while this week runs', async () => {
    // Thursday the 3rd of December: Monday the 23rd to Thursday the 26th of November.
    useCalendar.setState({ month: { year: 2026, month: 12 }, summaryPeriod: 'week' });
    answers['2026-11-23..2026-11-26'] = range([], { hours: 30, tips_earned: 400, total_earned: 3100 });

    await loadSummary();

    expect(useCalendar.getState().previousBaseline).toEqual({ hours: 30, tips_earned: 400, total_earned: 3100 });
  });

  it('keeps last month whole for the forecast when only the stretch could not be read', async () => {
    useCalendar.setState({ month: { year: 2026, month: 12 }, summaryPeriod: 'month' });
    api.days.mockImplementation(async (from: string, to: string) => {
      if (to === '2026-11-03') throw new Error('offline');

      return answers[`${from}..${to}`] ?? EMPTY_SUMMARY;
    });

    await loadSummary();

    expect(useCalendar.getState().previousSummary).toBe(november);
    // No arrows rather than arrows against the whole of last month.
    expect(useCalendar.getState().previousBaseline).toEqual({ hours: 0, tips_earned: 0, total_earned: 0 });
  });

  it('is the whole of it once the period is over', async () => {
    useCalendar.setState({ month: { year: 2026, month: 12 }, summaryPeriod: 'previous' });
    answers['2026-10-01..2026-10-31'] = range([], { hours: 80, tips_earned: 700, total_earned: 9700 });

    await loadSummary();

    // November is finished on the 3rd of December: whole against whole, and
    // nothing else asked for.
    expect(api.days).not.toHaveBeenCalledWith('2026-10-01', expect.not.stringMatching('2026-10-31'));
    expect(useCalendar.getState().previousBaseline).toEqual({ hours: 80, tips_earned: 700, total_earned: 9700 });
  });
});
