import {
  FORGOTTEN_AFTER,
  instantAt,
  isClock,
  startedAfterPlan as lateStart,
  windowOf,
} from '@/lib/shift-window-rule';

import { dayKeyOf } from './calendar';
import { hoursOn, WeekHours } from './types';

/**
 * When one placed shift opens and closes, as instants on this phone.
 *
 * The rule itself is shared/time/shift-window.ts, held with the server's
 * ShiftWindow.cs to shared/time/shift-window.cases.json: a phone watching a
 * shift close and the server closing it have to agree to the minute. This
 * side only turns its wall-clock answers into instants in the phone's zone.
 */
export interface ShiftWindow {
  opens: Date;
  closes: Date;
}

/** Sixteen hours on the clock is a forgotten shift, not a worked one: the line the web and the server's close draw too. */
export { FORGOTTEN_AFTER, isClock };

/** A whole time the way the server writes it: "9:30" is "09:30". */
export const tidyClock = (text: string): string => text.padStart(5, '0');

export const shiftWindow = (
  date: string,
  start: string,
  end: string,
  actualStart?: string | null,
  actualEnd?: string | null,
): ShiftWindow => {
  const { opens, closes } = windowOf(start, end, actualStart, actualEnd);

  return { opens: new Date(instantAt(date, opens)), closes: new Date(instantAt(date, closes)) };
};

/** A placed shift's window: its own hours, as placed, and whatever the clock really said. */
export const entryWindow = (
  date: string,
  entry: {
    start_time: string;
    end_time: string;
    actual_start: string | null;
    actual_end: string | null;
  },
): ShiftWindow =>
  shiftWindow(date, entry.start_time, entry.end_time, entry.actual_start, entry.actual_end);

/** The moment a start with no end beside it fell after its plan was over, or null for any other placement. The server draws the same line, so its stop and a clock's land on one end. */
export const startedAfterPlan = (
  date: string,
  start: string,
  end: string,
  actualStart: string | null | undefined,
  actualEnd: string | null | undefined,
): Date | null => {
  const late = lateStart(start, end, actualStart, actualEnd);

  return late === null ? null : new Date(instantAt(date, late));
};

/** The window a clock goes by. A start past its plan has only the limit left to stop it, which is where the server stops it too. */
export const clockWindow = (date: string, entry: Parameters<typeof entryWindow>[1]): ShiftWindow => {
  const late = startedAfterPlan(date, entry.start_time, entry.end_time, entry.actual_start, entry.actual_end);

  return late === null
    ? entryWindow(date, entry)
    : { opens: late, closes: new Date(late.getTime() + FORGOTTEN_AFTER) };
};

interface Clocked {
  start_time: string;
  end_time: string;
  week_hours?: WeekHours[];
  auto_clock: boolean;
}

/**
 * Whether a shift put on a date counts as worked from the start, the line the
 * server draws for a painted stroke. With the clock on, a shift painted on
 * today stays planned until it is over.
 */
export const placedWorked = (template: Clocked, date: string, now = new Date()): boolean => {
  if (!template.auto_clock) return date <= dayKeyOf(now);

  const { start_time, end_time } = hoursOn(template, date);

  return shiftWindow(date, start_time, end_time).closes.getTime() <= now.getTime();
};

/** Whether Фактически belongs on a shift still only planned: it is under way, or due today. */
export const clockDue = (
  date: string,
  entry: Parameters<typeof entryWindow>[1],
  now = new Date(),
): boolean => {
  if (date === dayKeyOf(now)) return true;

  const { opens, closes } = entryWindow(date, entry);

  return opens.getTime() <= now.getTime() && now.getTime() < closes.getTime();
};

interface Answered {
  worked: boolean;
  auto_closed: boolean;
}

/** Back on Planned with the close told to keep out: a person's answer, and nothing automatic overrules it. */
export const toldNo = (entry: Answered | undefined): boolean =>
  entry?.auto_closed === true && !entry.worked;

/** Whether a clock on this entry will be ended by the close, which is what it may promise. */
export const closesItself = (
  template: { auto_clock: boolean; archived: boolean } | undefined,
  entry: Answered | undefined,
): boolean => template?.auto_clock === true && !template.archived && !toldNo(entry);

/**
 * Whether a clock counting on the close finds its shift discarded elsewhere:
 * told no, with nothing left written on it. A clock started by hand since that
 * answer does not count on the close, and is whoever started it's to finish.
 */
export const thrownAway = (
  entry: (Answered & { actual_start: string | null; actual_end: string | null }) | undefined,
  autoClock: boolean | undefined,
): boolean =>
  autoClock === true
  && toldNo(entry)
  && entry?.actual_start === null
  && entry.actual_end === null;

/**
 * Whether turning a worked shift back to Planned has to tell the close to keep
 * out of it. Past its close the job would only mark it worked again, so the
 * flip goes out as an answer; a shift still running closes as usual.
 */
export const flipNeedsAnswer = (
  template: { auto_clock: boolean; archived: boolean } | undefined,
  date: string,
  entry: Parameters<typeof entryWindow>[1],
  now = new Date(),
): boolean =>
  template !== undefined
  && template.auto_clock
  && !template.archived
  && entryWindow(date, entry).closes.getTime() <= now.getTime();
