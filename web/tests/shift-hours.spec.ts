import { readFileSync } from 'node:fs';
import path from 'node:path';

import { afterAll, describe, expect, it } from 'vitest';

import { ShiftTemplate } from '@/lib/calendar/models';
import { FORGOTTEN_AFTER } from '@/lib/live/auto-clock';
import {
  atLocal,
  flatOf,
  hasEmptyRow,
  hoursLabel,
  hoursOn,
  isoWeekday,
  rowsOf,
  shiftWindow,
  startedAfterPlan,
  toggleWeekday,
  workedByDefault,
} from '@/lib/calendar/shift-hours';

const template = (over: Partial<ShiftTemplate> = {}): ShiftTemplate => ({
  id: 1,
  name: 'Bar',
  symbol: null,
  location_id: null,
  location_name: null,
  location_colour: null,
  colour: null,
  effective_colour: null,
  start_time: '11:00',
  end_time: '22:00',
  salary_period: 'hour',
  salary_amount: 200,
  revenue_percent: null,
  tip_source: 'personal',
  tip_pool_percent: null,
  break_minutes: 30,
  hours: 10.5,
  archived: false,
  week_hours: [],
  auto_clock: true,
  ...over,
});

interface WindowCase {
  name: string;
  date: string;
  zone: string;
  start: string;
  end: string;
  actual_start: string | null;
  actual_end: string | null;
  opens: string;
  closes: string;
  opens_utc: string;
  closes_utc: string;
  started_after_plan: string | null;
  limit_utc: string | null;
}

const cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/time/shift-window.cases.json'), 'utf8'),
) as { forgotten_after_hours: number; windows: WindowCase[]; parse: WindowCase[] };

const instant = (text: string): number => Date.parse(text.replace('Z', ':00Z'));

// The cases ShiftWindowTests.cs and the phone's suite run too: the server
// closing a shift and a client watching it close have to agree to the minute.
describe('the shared shift window cases', () => {
  const zone = process.env.TZ;

  afterAll(() => {
    if (zone === undefined) delete process.env.TZ;
    else process.env.TZ = zone;
  });

  it.each([...cases.windows, ...cases.parse].map((entry) => [entry.name, entry] as const))('%s', (_, entry) => {
    process.env.TZ = entry.zone;

    const plan = {
      start_time: entry.start,
      end_time: entry.end,
      actual_start: entry.actual_start,
      actual_end: entry.actual_end,
    };
    const window = shiftWindow(entry.date, plan);
    const late = startedAfterPlan(entry.date, plan);

    expect(window).toEqual({ opens: entry.opens, closes: entry.closes });
    expect(atLocal(window.opens)).toBe(instant(entry.opens_utc));
    expect(atLocal(window.closes)).toBe(instant(entry.closes_utc));
    expect(late).toBe(entry.started_after_plan);
    expect(late === null ? null : atLocal(late) + FORGOTTEN_AFTER).toBe(
      entry.limit_utc === null ? null : instant(entry.limit_utc),
    );
  });

  it('holds a clock to the same sixteen hours the server closes a forgotten shift at', () => {
    expect(FORGOTTEN_AFTER).toBe(cases.forgotten_after_hours * 3600_000);
  });
});

describe('atLocal', () => {
  it('reads wall-clock text on this device', () => {
    expect(atLocal('2026-11-02T22:00')).toBe(new Date(2026, 10, 2, 22, 0).getTime());
  });
});

describe('isoWeekday', () => {
  it('counts Monday as 1 and Sunday as 7', () => {
    expect(isoWeekday('2026-11-02')).toBe(1);
    expect(isoWeekday('2026-11-06')).toBe(5);
    expect(isoWeekday('2026-11-07')).toBe(6);
    expect(isoWeekday('2026-11-08')).toBe(7);
  });
});

describe('hoursOn', () => {
  const weekly = template({
    week_hours: [
      { weekday: 5, start_time: '11:00', end_time: '23:00' },
      { weekday: 6, start_time: '13:00', end_time: '23:00' },
      { weekday: 7, start_time: '13:00', end_time: '23:00' },
    ],
  });

  it('falls back to the usual hours on a weekday with no entry', () => {
    expect(hoursOn(weekly, '2026-11-02')).toEqual({ start_time: '11:00', end_time: '22:00', hours: 10.5 });
  });

  it('takes the weekday’s own hours, with the break out', () => {
    expect(hoursOn(weekly, '2026-11-06')).toEqual({ start_time: '11:00', end_time: '23:00', hours: 11.5 });
    expect(hoursOn(weekly, '2026-11-07')).toEqual({ start_time: '13:00', end_time: '23:00', hours: 9.5 });
    expect(hoursOn(weekly, '2026-11-08').start_time).toBe('13:00');
  });

  it('prices an overnight weekday across midnight', () => {
    const night = template({ week_hours: [{ weekday: 5, start_time: '22:00', end_time: '02:00' }] });

    expect(hoursOn(night, '2026-11-06').hours).toBe(3.5);
  });

  it('never goes under nothing when the break outlasts the day', () => {
    const short = template({
      break_minutes: 120,
      week_hours: [{ weekday: 1, start_time: '11:00', end_time: '12:00' }],
    });

    expect(hoursOn(short, '2026-11-02').hours).toBe(0);
  });
});

describe('hoursLabel', () => {
  const t = (key: string) => key;

  it('is the plain time for a template that runs one set of hours', () => {
    expect(hoursLabel(template(), t)).toBe('11:00–22:00');
  });

  it('marks one that varies, keeping the default time', () => {
    const label = hoursLabel(
      template({ week_hours: [{ weekday: 5, start_time: '11:00', end_time: '23:00' }] }),
      t,
    );

    expect(label).toContain('11:00–22:00');
    expect(label).toContain('varies by day');
  });
});

describe('the weekday rows', () => {
  const stored = [
    { weekday: 7, start_time: '13:00', end_time: '23:00' },
    { weekday: 5, start_time: '11:00', end_time: '23:00' },
    { weekday: 6, start_time: '13:00', end_time: '23:00' },
  ];

  it('groups identical times into one row, earliest weekday first', () => {
    expect(rowsOf(stored)).toEqual([
      { weekdays: [5], start: '11:00', end: '23:00' },
      { weekdays: [6, 7], start: '13:00', end: '23:00' },
    ]);
  });

  it('flattens back to what the server stores', () => {
    expect(flatOf(rowsOf(stored))).toEqual([
      { weekday: 5, start_time: '11:00', end_time: '23:00' },
      { weekday: 6, start_time: '13:00', end_time: '23:00' },
      { weekday: 7, start_time: '13:00', end_time: '23:00' },
    ]);
  });

  it('sends nothing for no rows and nothing for a row with no days', () => {
    expect(flatOf([])).toEqual([]);
    expect(flatOf([{ weekdays: [], start: '11:00', end: '23:00' }])).toEqual([]);
  });

  it('takes a weekday from another row when it is picked here', () => {
    const rows = toggleWeekday(rowsOf(stored), 0, 6);

    expect(rows[0].weekdays).toEqual([5, 6]);
    expect(rows[1].weekdays).toEqual([7]);
  });

  it('lets a weekday go when it is pressed again', () => {
    expect(toggleWeekday(rowsOf(stored), 1, 7)[1].weekdays).toEqual([6]);
  });
});

describe('hasEmptyRow', () => {
  const row = (...weekdays: number[]) => ({ weekdays, start: '13:00', end: '23:00' });

  it('catches a row saved with no days, which would otherwise vanish', () => {
    expect(hasEmptyRow([row(5), row()])).toBe(true);
  });

  it('catches a row whose last day was picked up by another', () => {
    const rows = toggleWeekday([row(6), row(7)], 1, 6);

    expect(hasEmptyRow(rows)).toBe(true);
  });

  it('passes rows that all say something, and no rows at all', () => {
    expect(hasEmptyRow([row(5), row(6, 7)])).toBe(false);
    expect(hasEmptyRow([])).toBe(false);
  });
});

describe('workedByDefault', () => {
  it('leaves a shift that closes itself planned until it is over', () => {
    const today = '2026-11-02';

    expect(workedByDefault(template(), today, new Date(2026, 10, 2, 12).getTime())).toBe(false);
    expect(workedByDefault(template(), today, new Date(2026, 10, 2, 22).getTime())).toBe(true);
  });

  it('takes the date’s own hours', () => {
    const friday = template({ week_hours: [{ weekday: 5, start_time: '11:00', end_time: '23:00' }] });

    expect(workedByDefault(friday, '2026-11-06', new Date(2026, 10, 6, 22, 30).getTime())).toBe(false);
  });

  it('keeps the old rule for one that does not: worked from its date on', () => {
    const manual = template({ auto_clock: false });

    expect(workedByDefault(manual, '2000-01-03', 0)).toBe(true);
    expect(workedByDefault(manual, '2099-01-03', 0)).toBe(false);
  });
});
