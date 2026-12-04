/* One copy, read by the web and by the phone. */

/**
 * When one placed shift opens and closes on the wall clock.
 *
 * The server closes a shift by this rule (ShiftWindow.cs, ShiftCloser) and a
 * client watches it close by it, so the two have to agree to the minute. The
 * cases in shift-window.cases.json beside this file are run by the server's
 * ShiftWindowTests and by both clients' suites: a change to the rule is a
 * change to those cases first.
 *
 * The arithmetic runs on minutes of a clock with no zones, counted from
 * midnight of the date the shift is placed on, as the server's does. Only the
 * answer becomes an instant, so the twelve-hour tie does not move on the two
 * nights a year that are not twenty-four hours long. An overnight shift
 * belongs to the date it starts on.
 */

const DAY = 24 * 60;
const HALF_DAY = 12 * 60;

/** Sixteen hours on the clock is a forgotten shift, not a worked one. The server's ShiftCloser.ForgottenAfter, checked against the cases. */
export const FORGOTTEN_AFTER = 16 * 3600_000;

/** Wall-clock edges in minutes from midnight of the shift's date: 26 hours on is 02:00 the next morning. */
export interface WallWindow {
  opens: number;
  closes: number;
}

const parse = (time: string | null | undefined, pattern: RegExp): number | null => {
  const match = pattern.exec(time ?? '');

  if (match === null) return null;

  const hours = Number(match[1]);
  const minutes = Number(match[2]);

  return hours < 24 && minutes < 60 ? hours * 60 + minutes : null;
};

/** Minutes past midnight, or null for anything that is not a time: "9:30" is a time, "вечером" is not. */
export const clockMinutes = (time: string | null | undefined): number | null =>
  parse(time, /^(\d{1,2}):(\d{2})/);

/** Whether a typed box holds a whole time rather than the start of one. */
export const isClock = (text: string): boolean => parse(text, /^(\d{1,2}):(\d{2})$/) !== null;

/** The occurrence of a clock time closest to the plan: an edge typed as 00:30 on a night shift means the 00:30 inside that night. */
const nearest = (minutes: number, anchor: number): number => {
  const found = Math.floor(anchor / DAY) * DAY + minutes;
  const off = found - anchor;

  // Exactly twelve hours either way is a tie, and the later one takes it.
  if (off <= -HALF_DAY) return found + DAY;
  if (off > HALF_DAY) return found - DAY;

  return found;
};

/** The plan's own edges. An end at or before the start is the next morning. */
const planOf = (start: string, end: string): WallWindow => {
  const from = clockMinutes(start) ?? 0;
  const to = clockMinutes(end) ?? 0;

  return { opens: from, closes: to + (to <= from ? DAY : 0) };
};

/** When a shift opens and closes: its plan, with whatever the clock really said read as the occurrence nearest the plan. An edge that is not a time is as good as not said. */
export function windowOf(
  start: string,
  end: string,
  actualStart?: string | null,
  actualEnd?: string | null,
): WallWindow {
  const plan = planOf(start, end);
  const began = clockMinutes(actualStart);
  const ended = clockMinutes(actualEnd);
  const opens = began === null ? plan.opens : nearest(began, plan.opens);
  const closes = ended === null ? plan.closes : nearest(ended, plan.closes);

  // A shift cannot close at or before the moment it opens.
  return { opens, closes: closes <= opens ? closes + DAY : closes };
}

/**
 * The moment a start with no end beside it fell after its plan was over, or
 * null for any other placement.
 *
 * windowOf reads a start against the plan's start, which suits one typed a
 * little early or late and nothing else: on a plan of 09:00 to 17:00 it puts
 * 22:00 on the evening before and pushes the close round from 18:00. So this
 * reads it against the whole plan, on whichever side it sits closer to, and a
 * clock on it has only the limit left to stop it. An end said beside the
 * start is an answer, and windowOf takes that.
 */
export function startedAfterPlan(
  start: string,
  end: string,
  actualStart: string | null | undefined,
  actualEnd: string | null | undefined,
): number | null {
  const began = clockMinutes(actualStart);

  if (began === null || clockMinutes(actualEnd) !== null) return null;

  const plan = planOf(start, end);
  const onClose = Math.floor(plan.closes / DAY) * DAY + began;
  const after = onClose < plan.closes ? onClose + DAY : onClose;
  const before = after - DAY;

  if (before >= plan.opens) return null;

  // Exactly between the two is a tie, and the later one takes it.
  return after - plan.closes <= plan.opens - before ? after : null;
}

const pad = (value: number): string => `${value}`.padStart(2, '0');

/** Minutes from midnight of a date as wall-clock text, 'YYYY-MM-DDTHH:mm'; a day and a half on lands on the right date. */
export function wallText(date: string, minutes: number): string {
  const [year, month, day] = date.split('-').map(Number);
  const days = Math.floor(minutes / DAY);
  const within = minutes - days * DAY;
  const on = new Date(Date.UTC(year, month - 1, day + days));

  return `${on.getUTCFullYear()}-${pad(on.getUTCMonth() + 1)}-${pad(on.getUTCDate())}T${pad(Math.floor(within / 60))}:${pad(within % 60)}`;
}

/**
 * Minutes from midnight of a date as an instant in this device's zone, read
 * as the server's AppClock.ToUtc reads it so neither calls a shift over
 * first: a time the clocks skip lands past the jump, and a time they repeat
 * is the later one.
 */
export function instantAt(date: string, minutes: number): number {
  const [year, month, day] = date.split('-').map(Number);
  const within = ((minutes % DAY) + DAY) % DAY;
  const hours = Math.floor(within / 60);
  const first = new Date(year, month - 1, day, 0, minutes).getTime();
  const again = new Date(first + 3_600_000);

  return again.getHours() === hours && again.getMinutes() === within % 60 ? again.getTime() : first;
}
