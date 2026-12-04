import type { DaySave } from './types';

/**
 * The largest single amount the server takes in any money field
 * (server/src/Domain/Entities/MoneyLimits.cs), checked before a day goes out.
 * The site checks the same number (web/src/lib/calendar/money-limits.ts).
 *
 * A figure past it, or below nought, used to be sent, refused, and reported
 * in a line at the top of the screen, away from the box it was typed in.
 */
export const MAX_AMOUNT = 100_000_000;

const TOO_LARGE = 'Сумма не может быть больше 100 000 000.';

/** What is wrong with a shift's takings, or null. Only the bound: the server takes any takings below it. */
export function takingsProblem(value: number | null | undefined): string | null {
  if (value === null || value === undefined) return null;

  return !Number.isFinite(value) || value > MAX_AMOUNT ? TOO_LARGE : null;
}

/** What is wrong with the day's money boxes, as a phrase to say beside them, or null where nothing is. */
export function dayAmountProblem(
  day: Pick<DaySave, 'tips' | 'tips_cash' | 'tip_pool' | 'deductions'> & {
    shifts?: readonly Pick<DaySave['shifts'][number], 'revenue'>[];
  },
): string | null {
  const amounts = [day.tips, day.tips_cash, day.tip_pool, day.deductions].filter(
    (value): value is number => value !== null && value !== undefined,
  );

  if (amounts.some((value) => !Number.isFinite(value) || value > MAX_AMOUNT)) return TOO_LARGE;

  if (amounts.some((value) => value < 0)) return 'Сумма не может быть отрицательной.';

  // The takings go out in the same save and the server bounds them with the
  // same number; a till's worth of nines there was refused like any other.
  return (day.shifts ?? []).map((entry) => takingsProblem(entry.revenue)).find((problem) => problem !== null) ?? null;
}
