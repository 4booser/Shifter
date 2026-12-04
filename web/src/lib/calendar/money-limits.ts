/**
 * The largest single amount the server takes in any money field
 * (server/src/Domain/Entities/MoneyLimits.cs), checked here before sending.
 *
 * Twenty nines typed into «Tips» used to go through and swell every month,
 * year and forecast the day was part of; a minus went out, came back refused,
 * and the refusal was shown three thousand pixels above the box. The same
 * words as the server's, so the dictionary says them either way.
 */
export const MAX_AMOUNT = 100_000_000;

export const TOO_LARGE = 'An amount must be at most 100 000 000.';

/** What is wrong with one typed amount, as a dictionary key, or null where nothing is. */
export function amountProblem(value: number | null | undefined, negative: string): string | null {
  if (value === null || value === undefined) return null;
  if (!Number.isFinite(value) || value > MAX_AMOUNT) return TOO_LARGE;
  if (value < 0) return negative;

  return null;
}

/** The day panel's money boxes, each with what is wrong with it. */
export interface DayAmountProblems {
  tips: string | null;
  tipsCash: string | null;
  tipPool: string | null;
  deductions: string | null;
}

export function dayAmountProblems(day: {
  tips: number | null;
  tips_cash: number | null;
  tip_pool: number | null;
  deductions: number | null;
}): DayAmountProblems {
  return {
    tips: amountProblem(day.tips, 'Tips cannot be negative.'),
    tipsCash: amountProblem(day.tips_cash, 'Tips cannot be negative.'),
    tipPool: amountProblem(day.tip_pool, 'Tips cannot be negative.'),
    deductions: amountProblem(day.deductions, 'Deductions cannot be negative.'),
  };
}

/** Whether any box holds a figure the server would refuse: then nothing is sent until it is put right. */
export function anyAmountProblem(problems: DayAmountProblems): boolean {
  return Object.values(problems).some((problem) => problem !== null);
}
