/// <reference types="node" />
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { afterAll, describe, expect, it } from 'vitest';

import {
  clockDue,
  clockWindow,
  closesItself,
  FORGOTTEN_AFTER,
  flipNeedsAnswer,
  placedWorked,
  shiftWindow,
  startedAfterPlan,
  thrownAway,
  toldNo,
} from '@/lib/shift-window';
import { hoursOn, isoWeekday, templateHoursOn } from '@/lib/types';

const shown = (at: Date) =>
  `${`${at.getMonth() + 1}`.padStart(2, '0')}-${`${at.getDate()}`.padStart(2, '0')} `
  + `${`${at.getHours()}`.padStart(2, '0')}:${`${at.getMinutes()}`.padStart(2, '0')}`;

interface WindowCase {
  name: string;
  date: string;
  zone: string;
  start: string;
  end: string;
  actual_start: string | null;
  actual_end: string | null;
  opens_utc: string;
  closes_utc: string;
  started_after_plan: string | null;
  limit_utc: string | null;
}

const cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/time/shift-window.cases.json'), 'utf8'),
) as { forgotten_after_hours: number; windows: WindowCase[]; parse: WindowCase[] };

const instant = (text: string): number => Date.parse(text.replace('Z', ':00Z'));

// The cases ShiftWindowTests.cs and the web's suite run too: a phone and a
// server closing one shift have to agree to the minute.
describe('the shared shift window cases', () => {
  const zone = process.env.TZ;

  afterAll(() => {
    if (zone === undefined) delete process.env.TZ;
    else process.env.TZ = zone;
  });

  it.each([...cases.windows, ...cases.parse].map((entry) => [entry.name, entry] as const))('%s', (_, entry) => {
    process.env.TZ = entry.zone;

    const { opens, closes } = shiftWindow(entry.date, entry.start, entry.end, entry.actual_start, entry.actual_end);
    const late = startedAfterPlan(entry.date, entry.start, entry.end, entry.actual_start, entry.actual_end);
    const clock = clockWindow(entry.date, {
      start_time: entry.start,
      end_time: entry.end,
      actual_start: entry.actual_start,
      actual_end: entry.actual_end,
    });

    expect(opens.getTime()).toBe(instant(entry.opens_utc));
    expect(closes.getTime()).toBe(instant(entry.closes_utc));
    expect(late === null ? null : shown(late)).toBe(
      entry.started_after_plan === null ? null : shown(new Date(entry.started_after_plan)),
    );

    // A late start runs a clock to the limit, where the server stops it; any
    // other is the window itself.
    expect(clock.closes.getTime()).toBe(entry.limit_utc === null ? closes.getTime() : instant(entry.limit_utc));
  });

  it('holds a clock to the same sixteen hours the server closes a forgotten shift at', () => {
    expect(FORGOTTEN_AFTER).toBe(cases.forgotten_after_hours * 3600_000);
  });

  it('survives the night the clocks skip', () => {
    process.env.TZ = 'Europe/Kyiv';

    expect(Number.isNaN(shiftWindow('2026-03-29', '03:30', '04:30').opens.getTime())).toBe(false);
  });
});

describe('weekday hours', () => {
  const template = {
    start_time: '11:00',
    end_time: '22:00',
    break_minutes: 30,
    week_hours: [
      { weekday: 5, start_time: '11:00', end_time: '23:00' },
      { weekday: 6, start_time: '13:00', end_time: '23:00' },
      { weekday: 7, start_time: '13:00', end_time: '23:00' },
    ],
  };

  it('numbers the days the ISO way', () => {
    expect(isoWeekday('2026-11-02')).toBe(1);
    expect(isoWeekday('2026-11-06')).toBe(5);
    expect(isoWeekday('2026-11-07')).toBe(6);
    expect(isoWeekday('2026-11-08')).toBe(7);
  });

  it('keeps the usual hours on a day with no entry of its own', () => {
    expect(hoursOn(template, '2026-11-02')).toEqual({ start_time: '11:00', end_time: '22:00' });
  });

  it('runs a weekday with its own entry on those hours', () => {
    expect(hoursOn(template, '2026-11-06')).toEqual({ start_time: '11:00', end_time: '23:00' });
    expect(hoursOn(template, '2026-11-07')).toEqual({ start_time: '13:00', end_time: '23:00' });
    expect(hoursOn(template, '2026-11-08')).toEqual({ start_time: '13:00', end_time: '23:00' });
  });

  it('copes with a template the server has not told about weekdays', () => {
    const { week_hours: _none, ...plain } = template;

    expect(hoursOn(plain, '2026-11-06')).toEqual({ start_time: '11:00', end_time: '22:00' });
  });

  it('prices the day on the hours it actually runs', () => {
    expect(templateHoursOn(template, '2026-11-02')).toBe(10.5);
    expect(templateHoursOn(template, '2026-11-06')).toBe(11.5);
    expect(templateHoursOn(template, '2026-11-08')).toBe(9.5);
  });
});

describe('whether a shift counts as worked the moment it is put on a day', () => {
  const clocked = {
    start_time: '11:00',
    end_time: '22:00',
    auto_clock: true,
    week_hours: [{ weekday: 5, start_time: '11:00', end_time: '23:00' }],
  };

  it('keeps a shift painted on today planned until it is over', () => {
    expect(placedWorked(clocked, '2026-11-02', new Date(2026, 10, 2, 12, 0))).toBe(false);
    expect(placedWorked(clocked, '2026-11-02', new Date(2026, 10, 2, 22, 0))).toBe(true);
  });

  it('reads the close off that weekday’s hours', () => {
    expect(placedWorked(clocked, '2026-11-06', new Date(2026, 10, 6, 22, 30))).toBe(false);
  });

  it('marks an earlier day worked and a later one planned', () => {
    expect(placedWorked(clocked, '2026-11-01', new Date(2026, 10, 2, 12, 0))).toBe(true);
    expect(placedWorked(clocked, '2026-11-03', new Date(2026, 10, 2, 12, 0))).toBe(false);
  });

  it('keeps the old line by the date with the clock off', () => {
    const off = { ...clocked, auto_clock: false };

    expect(placedWorked(off, '2026-11-02', new Date(2026, 10, 2, 12, 0))).toBe(true);
    expect(placedWorked(off, '2026-11-03', new Date(2026, 10, 2, 12, 0))).toBe(false);
  });
});

describe('where the phone has to act on a planned shift', () => {
  const entry = { start_time: '22:00', end_time: '02:00', actual_start: null, actual_end: null };

  it('offers Фактически on a shift due today', () => {
    expect(clockDue('2026-11-02', entry, new Date(2026, 10, 2, 9, 0))).toBe(true);
  });

  it('offers it past midnight while last night is still running', () => {
    expect(clockDue('2026-11-02', entry, new Date(2026, 10, 3, 1, 0))).toBe(true);
    expect(clockDue('2026-11-02', entry, new Date(2026, 10, 3, 3, 0))).toBe(false);
  });

  it('keeps it off a day ahead', () => {
    expect(clockDue('2026-11-03', entry, new Date(2026, 10, 2, 9, 0))).toBe(false);
  });

  const template = { auto_clock: true, archived: false };

  it('tells the close to keep out of a flip made after the shift was over', () => {
    expect(flipNeedsAnswer(template, '2026-11-02', entry, new Date(2026, 10, 3, 3, 0))).toBe(true);
  });

  it('says nothing for a flip while the shift still runs', () => {
    expect(flipNeedsAnswer(template, '2026-11-02', entry, new Date(2026, 10, 3, 1, 0))).toBe(false);
  });

  it('says nothing where the server would not close it anyway', () => {
    const now = new Date(2026, 10, 3, 3, 0);

    expect(flipNeedsAnswer({ auto_clock: false, archived: false }, '2026-11-02', entry, now)).toBe(false);
    expect(flipNeedsAnswer({ auto_clock: true, archived: true }, '2026-11-02', entry, now)).toBe(false);
    expect(flipNeedsAnswer(undefined, '2026-11-02', entry, now)).toBe(false);
  });
});

describe('a shift told to keep the close out', () => {
  const planned = { worked: false, auto_closed: true, actual_start: null, actual_end: null };
  const clockOn = { auto_clock: true, archived: false };

  it('is a stamp on a shift still planned', () => {
    expect(toldNo(planned)).toBe(true);
    expect(toldNo({ ...planned, worked: true })).toBe(false);
    expect(toldNo({ ...planned, auto_closed: false })).toBe(false);
    expect(toldNo(undefined)).toBe(false);
  });

  it('does not close itself, whatever its template says', () => {
    expect(closesItself(clockOn, planned)).toBe(false);
    expect(closesItself(clockOn, { ...planned, auto_closed: false })).toBe(true);
  });

  it('closes itself on nothing the template rules out', () => {
    const open = { ...planned, auto_closed: false };

    expect(closesItself({ auto_clock: false, archived: false }, open)).toBe(false);
    expect(closesItself({ auto_clock: true, archived: true }, open)).toBe(false);
    expect(closesItself(undefined, open)).toBe(false);
  });

  it('reads as thrown away when a closing clock finds nothing written on it', () => {
    expect(thrownAway(planned, true)).toBe(true);
  });

  it('does not read so with a start written, or a clock somebody started since', () => {
    expect(thrownAway({ ...planned, actual_start: '11:00' }, true)).toBe(false);
    expect(thrownAway({ ...planned, actual_end: '22:00' }, true)).toBe(false);
    expect(thrownAway(planned, false)).toBe(false);
  });

  it('does not read so on a shift nobody answered', () => {
    expect(thrownAway({ ...planned, auto_closed: false }, true)).toBe(false);
    expect(thrownAway({ ...planned, worked: true }, true)).toBe(false);
    expect(thrownAway(undefined, true)).toBe(false);
  });
});
