import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { forecastFor, forecastOfRange } from '@/lib/calendar/forecast';
import { CalendarDayData, EMPTY_SUMMARY } from '@/lib/calendar/models';

interface Case {
  name: string;
  from: string;
  to: string;
  today: string;
  days: { date: string; earned: number; planned: number }[];
  away?: string[];
  outside: { earned: number; planned: number };
  expected: {
    elapsed: number;
    remaining: number;
    earned_so_far: number;
    planned_ahead: number;
    projected: number;
    rounded: number;
  };
}

const cases = (
  JSON.parse(
    readFileSync(path.resolve(import.meta.dirname, '../../shared/forecast/forecast.cases.json'), 'utf8'),
  ) as { cases: Case[] }
).cases;

function day(date: string, earned: number, planned: number): CalendarDayData {
  return {
    date,
    shifts: [],
    sales: [],
    tips: null,
    tips_cash: null,
    tip_pool: null,
    tip_out: 0,
    deductions: 0,
    note: null,
    colour: null,
    below_floor: false,
    hours: 0,
    earned,
    planned,
  };
}

describe('the month’s forecast, against the cases the server runs too', () => {
  it.each(cases.map((entry) => [entry.name, entry] as const))('%s', (_name, entry) => {
    const result = forecastFor(
      entry.days.map((item) => day(item.date, item.earned, item.planned)),
      entry.from,
      entry.to,
      new Set(entry.away ?? []),
      null,
      { outside: entry.outside, today: entry.today },
    );

    expect(result.elapsed).toBe(entry.expected.elapsed);
    expect(result.remaining).toBe(entry.expected.remaining);
    expect(result.earnedSoFar).toBeCloseTo(entry.expected.earned_so_far, 2);
    expect(result.plannedAhead).toBeCloseTo(entry.expected.planned_ahead, 2);
    expect(result.projected).toBeCloseTo(entry.expected.projected, 2);
    expect(Math.round(result.projected)).toBe(entry.expected.rounded);
  });
});

describe('a range read whole', () => {
  it('takes the wage and the leave off the response', () => {
    // The demo month on the 3rd: 2 990 on the days, 236.25 of wage beside
    // them, twelve shifts of 1 460 booked and a week of leave at the end.
    const days = [day('2026-12-01', 1000, 0), day('2026-12-02', 990, 0), day('2026-12-03', 1000, 0), day('2026-12-10', 0, 1460)];
    const summary = {
      ...EMPTY_SUMMARY,
      days,
      total_earned: 3226.25,
      planned_earned: 1460 + 500,
      events: [
        {
          id: 1,
          name: 'Leave',
          symbol: null,
          colour: '#000000',
          start_date: '2026-12-25',
          end_date: '2026-12-31',
          start_time: null,
          end_time: null,
          note: null,
          kind: 'vacation' as const,
          days: 7,
          repeat_weekdays: null,
          repeat_until: null,
          cost: 0,
          template_id: null,
        },
      ],
    };

    const result = forecastOfRange(summary, '2026-12-01', '2026-12-31', null, '2026-12-03');

    expect(result.earnedSoFar).toBeCloseTo(3226.25, 2);
    // The booked shift and the 500 of wage that comes with the shifts ahead.
    expect(result.plannedAhead).toBeCloseTo(1960, 2);
    // 28 days ahead, one booked and seven on leave: twenty at 2 990 / 3.
    expect(result.projected).toBeCloseTo(3226.25 + 1960 + (2990 / 3) * 20, 2);
  });
});
