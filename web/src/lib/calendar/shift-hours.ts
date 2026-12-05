import { clockMinutes, instantAt, startedAfterPlan as lateStart, wallText, windowOf } from '@/lib/time/shift-window';

import { fromKey, todayKey } from './calendar-date';
import { ShiftTemplate, WeekHours } from './models';

/** When a shift runs: a template's hours on a given date, and the window a placed shift opens and closes in. */

const DAY = 24 * 60;

const minutesOf = (time: string): number => clockMinutes(time) ?? 0;

/** ISO, the numbering week_hours is written in: Monday is 1, Sunday is 7. */
export const isoWeekday = (key: string): number => ((fromKey(key).getDay() + 6) % 7) + 1;

export interface DayHours {
  /** "HH:mm". */
  start_time: string;
  end_time: string;
  /** Paid hours, the break already out. */
  hours: number;
}

/**
 * Real minutes from one wall time to another on a date here, an end at or
 * before the start running into the next day; equal edges are no time at all.
 * Measured between the two instants the wall readings name, as the server
 * pays them: on the night the clocks go back 22:00–06:00 is nine hours, on the
 * night they go forward seven, and every other night eight.
 */
export function spanMinutes(date: string, start: string, end: string): number {
  const from = minutesOf(start);
  let to = minutesOf(end);

  if (to === from) return 0;
  if (to < from) to += DAY;

  return Math.max(0, Math.round((instantAt(date, to) - instantAt(date, from)) / 60_000));
}

/** The wall's own minutes between two times, wrapping midnight. */
const wallMinutes = (start: string, end: string): number => (minutesOf(end) - minutesOf(start) + DAY) % DAY;

/** Paid hours of a span on a date, rounded the way the server rounds them. */
const paidHours = (date: string, start: string, end: string, breakMinutes: number): number =>
  Math.round((Math.max(0, spanMinutes(date, start, end) - breakMinutes) / 60) * 100) / 100;

/** What a template runs on one date: its weekday's own hours where it has them, its usual ones otherwise. */
export function hoursOn(template: ShiftTemplate, key: string): DayHours {
  const weekday = isoWeekday(key);
  const own = template.week_hours.find((entry) => entry.weekday === weekday);

  if (own === undefined) {
    // The template's own figure, plus the hour a change of the clocks adds
    // or takes away on this date, as the server will count the placement.
    const shift = spanMinutes(key, template.start_time, template.end_time)
      - wallMinutes(template.start_time, template.end_time);

    return {
      start_time: template.start_time,
      end_time: template.end_time,
      hours: shift === 0 ? template.hours : Math.max(0, Math.round((template.hours + shift / 60) * 100) / 100),
    };
  }

  return {
    start_time: own.start_time,
    end_time: own.end_time,
    hours: paidHours(key, own.start_time, own.end_time, template.break_minutes),
  };
}

/** A template's usual time for a label, marked where it does not hold every day. */
export function hoursLabel(template: ShiftTemplate, t: (key: string) => string): string {
  const usual = `${template.start_time}–${template.end_time}`;

  return template.week_hours.length === 0 ? usual : `${usual} · ${t('varies by day')}`;
}

/** One row of the weekday editor: several days sharing one set of hours. */
export interface WeekRow {
  weekdays: number[];
  /** "HH:mm". */
  start: string;
  end: string;
}

/** Stored hours as rows: identical times share a row, earliest weekday first. */
export function rowsOf(hours: WeekHours[]): WeekRow[] {
  const rows = new Map<string, WeekRow>();

  for (const entry of [...hours].sort((one, two) => one.weekday - two.weekday)) {
    const shared = `${entry.start_time}-${entry.end_time}`;
    const row = rows.get(shared);

    if (row === undefined) {
      rows.set(shared, { weekdays: [entry.weekday], start: entry.start_time, end: entry.end_time });
    } else {
      row.weekdays.push(entry.weekday);
    }
  }

  return [...rows.values()];
}

/** Rows back as the flat list the server stores; a row with no days says nothing. */
export function flatOf(rows: WeekRow[]): WeekHours[] {
  return rows
    .flatMap((row) =>
      row.weekdays.map((weekday) => ({ weekday, start_time: row.start, end_time: row.end })),
    )
    .sort((one, two) => one.weekday - two.weekday);
}

/** Whether a row was left with no days, which saved as it stands would vanish without a word and leave those days on the main time. */
export const hasEmptyRow = (rows: WeekRow[]): boolean => rows.some((row) => row.weekdays.length === 0);

/** Flips a weekday in one row. A day runs one set of hours, so picking it here takes it from any other row. */
export function toggleWeekday(rows: WeekRow[], index: number, weekday: number): WeekRow[] {
  return rows.map((row, at) => {
    if (at !== index) return { ...row, weekdays: row.weekdays.filter((day) => day !== weekday) };

    return row.weekdays.includes(weekday)
      ? { ...row, weekdays: row.weekdays.filter((day) => day !== weekday) }
      : { ...row, weekdays: [...row.weekdays, weekday].sort((one, two) => one - two) };
  });
}

/** What the time rule needs of a placed shift. */
export interface ShiftPlan {
  start_time: string;
  end_time: string;
  actual_start?: string | null;
  actual_end?: string | null;
}

/** Wall-clock edges as 'YYYY-MM-DDTHH:mm', comparable as text. */
export interface ShiftWindow {
  opens: string;
  closes: string;
}

// The rule itself is shared/time/shift-window.ts, held with the server's
// ShiftWindow.cs to shared/time/shift-window.cases.json. This side only puts
// its answers in the shape the web works in: wall-clock text on the shift's
// date, and instants on this device.
/** When a shift placed on a date opens and closes. An overnight shift belongs to the date it starts on. */
export function shiftWindow(date: string, plan: ShiftPlan): ShiftWindow {
  const window = windowOf(plan.start_time, plan.end_time, plan.actual_start, plan.actual_end);

  return { opens: wallText(date, window.opens), closes: wallText(date, window.closes) };
}

/** The moment a start with no end beside it fell after its plan was over, or null for any other placement. The server draws the same line, so its stop and a clock's land on one end. */
export function startedAfterPlan(date: string, plan: ShiftPlan): string | null {
  const late = lateStart(plan.start_time, plan.end_time, plan.actual_start, plan.actual_end);

  return late === null ? null : wallText(date, late);
}

/** A wall-clock edge as an instant here. Read as the server reads it, so neither calls a shift over first: a time the clocks skip lands past the jump, and a time they repeat is the later one. */
export function atLocal(wall: string): number {
  const [date, time] = wall.split('T');

  return instantAt(date, minutesOf(time));
}

/** Matches the server's rule: a shift that closes itself stays planned until it is over; any other is worked from its date on. */
export function workedByDefault(template: ShiftTemplate, key: string, now: number): boolean {
  if (!template.auto_clock) return key <= todayKey();

  return atLocal(shiftWindow(key, hoursOn(template, key)).closes) <= now;
}
