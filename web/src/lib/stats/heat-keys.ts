import { shiftDays } from '@/lib/calendar/calendar-date';

/**
 * The year's heat grid walked from the keyboard, as one stop.
 *
 * Every day of the year used to be a tab stop of its own: two hundred of them
 * between the top of the statistics and whatever came after the grid, the
 * phone's tab bar included. The grid is now entered once and walked with the
 * arrows, the way the month grid on the calendar is: a week is a column, so
 * left and right move a week and up and down move a day.
 *
 * `days` is every date that has a cell, in any order; the answer is the date
 * to move to, or null where the key is not one of these or leads off the grid.
 */
export function heatTarget(days: readonly string[], from: string, key: string): string | null {
  const has = new Set(days);
  const sorted = [...has].sort();

  const target =
    key === 'ArrowLeft'
      ? shiftDays(from, -7)
      : key === 'ArrowRight'
        ? shiftDays(from, 7)
        : key === 'ArrowUp'
          ? shiftDays(from, -1)
          : key === 'ArrowDown'
            ? shiftDays(from, 1)
            : key === 'Home'
              ? sorted[0]
              : key === 'End'
                ? sorted.at(-1)
                : undefined;

  return target !== undefined && has.has(target) ? target : null;
}

/** The cell that holds the grid's one tab stop: the one picked, or else the newest day that is not in the future. */
export function heatEntry(days: readonly string[], picked: string | null, today: string): string | null {
  if (picked !== null && days.includes(picked)) return picked;

  const past = days.filter((day) => day <= today).sort();

  return past.at(-1) ?? [...days].sort()[0] ?? null;
}
