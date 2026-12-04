/* One copy, read by the web and by the phone. */

/**
 * The money fields of a day as the server sends them.
 *
 * `earned` is the day's own money: its shifts with their night and holiday
 * premium, sales and tips, less tip-out and deductions. Overtime and the
 * weekly and monthly wage belong to a period, a week's threshold and a
 * month's salary, and come beside it: `overtime` is what the hours past the
 * week's threshold worked that day add, `salary` the day's share of its wage.
 * Both are null where the server answered without the week around the day,
 * as it does to a save, and absent on a day kept from before it sent them.
 */
export interface DayMoney {
  earned: number;
  overtime?: number | null;
  salary?: number | null;
}

/**
 * What a day adds to any range it is in.
 *
 * Over the days of a range these add up to the range's `total_earned` to the
 * kopeck, so a week, a month or twelve weeks summed here say what the server
 * says that span came to. A day compared with another day (the best one, the
 * median, a weekday's average) is its own `earned`: a share of a salary is no
 * part of what makes one day better than another.
 */
export const earnedInRange = (day: DayMoney | null | undefined): number =>
  day == null ? 0 : day.earned + (day.overtime ?? 0) + (day.salary ?? 0);

/** The days of a span added up as the server adds the span up. */
export const sumEarned = (days: Iterable<DayMoney | null | undefined>): number => {
  let total = 0;

  for (const day of days) total += earnedInRange(day);

  return total;
};

/**
 * A day that came back from a save, with the parts the save could not know.
 *
 * A save is answered without the week around the day, so its overtime and
 * salary are null; the figures the last read of the range worked out stay
 * until the range is read again, rather than dropping to nothing for a moment.
 */
export const withParts = <T extends DayMoney>(fresh: T, held: DayMoney | null | undefined): T =>
  fresh.overtime != null && fresh.salary != null
    ? fresh
    : {
        ...fresh,
        overtime: fresh.overtime ?? held?.overtime ?? null,
        salary: fresh.salary ?? held?.salary ?? null,
      };
