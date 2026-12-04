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

/** What is wrong with a shift's takings, or null. Only the bound: the server takes any takings below it. */
export function takingsProblem(value: number | null | undefined): string | null {
  if (value === null || value === undefined) return null;

  return !Number.isFinite(value) || value > MAX_AMOUNT ? TOO_LARGE : null;
}

/** The day panel's money boxes, each with what is wrong with it. */
export interface DayAmountProblems {
  tips: string | null;
  tipsCash: string | null;
  tipPool: string | null;
  deductions: string | null;
  /** Each shift's takings box that holds a figure the server would refuse, by shift. */
  takings: Readonly<Record<number, string>>;
}

export function dayAmountProblems(day: {
  tips: number | null;
  tips_cash: number | null;
  tip_pool: number | null;
  deductions: number | null;
  shifts?: readonly { shift_id: number; revenue?: number | null }[];
}): DayAmountProblems {
  // The takings ride in the same save and the server bounds them with the
  // same number: left out here, a till's worth of nines went out and the
  // refusal came back a screen away from the box.
  const takings: Record<number, string> = {};

  for (const entry of day.shifts ?? []) {
    const problem = takingsProblem(entry.revenue);

    if (problem !== null) takings[entry.shift_id] = problem;
  }

  return {
    tips: amountProblem(day.tips, 'Tips cannot be negative.'),
    tipsCash: amountProblem(day.tips_cash, 'Tips cannot be negative.'),
    tipPool: amountProblem(day.tip_pool, 'Tips cannot be negative.'),
    deductions: amountProblem(day.deductions, 'Deductions cannot be negative.'),
    takings,
  };
}

/** The first thing wrong with the day's boxes, or null where every one would be taken. */
export function firstAmountProblem(problems: DayAmountProblems): string | null {
  return (
    [problems.tips, problems.tipsCash, problems.tipPool, problems.deductions, ...Object.values(problems.takings)].find(
      (problem) => problem !== null,
    ) ?? null
  );
}

/** Whether any box holds a figure the server would refuse: then nothing is sent until it is put right. */
export function anyAmountProblem(problems: DayAmountProblems): boolean {
  return firstAmountProblem(problems) !== null;
}
