import { addMonths, keysBetween, monthBounds, shiftDays } from './calendar-date';
import { DaysResponse } from './models';

/** The summary's periods, as the dashboard names them. */
export type ComparedPeriod = 'month' | 'previous' | 'week' | 'all';

/** What the arrows beside the summary's totals are worked out from. */
export interface Baseline {
  hours: number;
  tips_earned: number;
  total_earned: number;
}

/**
 * The period a summary is set against.
 *
 * A month against the calendar month before it, a week against the week
 * before. The window "of the same length immediately before" a March is the
 * 29th of January to the 28th of February, which is no month anybody means
 * by "last month".
 */
export function previousWindow(period: ComparedPeriod, from: string, to: string): { from: string; to: string } {
  if (period === 'month' || period === 'previous') {
    const before = addMonths({ year: Number(from.slice(0, 4)), month: Number(from.slice(5, 7)) }, -1);

    return monthBounds(`${before.year}-${`${before.month}`.padStart(2, '0')}-01`);
  }

  if (period === 'week') return { from: shiftDays(from, -7), to: shiftDays(to, -7) };

  const span = keysBetween(from, to).length;
  const previousTo = shiftDays(from, -1);

  return { from: shiftDays(previousTo, -(span - 1)), to: previousTo };
}

/**
 * The last day of the previous period that a running one is fair against, or
 * null where the whole of it is, totals and all.
 *
 * Only worked money counts in the totals, so a month three days old set
 * against the whole of the last one read «−92%» in red until its final day.
 * A running month is set against the same days of the month before (the 1st
 * to today's date, as the day's summary does), a running week against the
 * same weekdays of the week before. A finished period, or one not yet begun,
 * is compared whole with whole.
 */
export function comparableUpTo(
  period: ComparedPeriod,
  current: { from: string; to: string },
  previous: { from: string; to: string },
  today: string,
): string | null {
  // Its last day is still running: the month is over at midnight, not before.
  if (today < current.from || today > current.to) return null;

  if (period === 'week') return shiftDays(today, -7);

  // «Last month» is a running one too while the calendar is turned to the
  // month after this: the same month, the same cut.
  if (period === 'month' || period === 'previous') {
    const day = Number(today.slice(8, 10));
    const last = Number(previous.to.slice(8, 10));

    // The 30th of March against all of February's days: there is no later
    // day of it. Still read off the days, so the arrow keeps saying what the
    // day's summary says right to the end of the month.
    return day >= last ? previous.to : `${previous.from.slice(0, 8)}${`${day}`.padStart(2, '0')}`;
  }

  return null;
}

/**
 * The previous period's figures up to that day.
 *
 * Read off the days, as the day's summary reads them, so the arrow beside
 * «Earned» and its «than by this day last month» say the same thing.
 */
export function baselineFor(previous: DaysResponse, upTo: string | null): Baseline {
  if (upTo === null) {
    return { hours: previous.hours, tips_earned: previous.tips_earned, total_earned: previous.total_earned };
  }

  return previous.days
    .filter((day) => day.date <= upTo)
    .reduce<Baseline>(
      (sum, day) => ({
        hours: sum.hours + day.hours,
        tips_earned: sum.tips_earned + (day.tips ?? 0),
        total_earned: sum.total_earned + day.earned,
      }),
      { hours: 0, tips_earned: 0, total_earned: 0 },
    );
}
