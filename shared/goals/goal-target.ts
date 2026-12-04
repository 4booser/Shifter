/* One copy, read by the web and by the phone. */

/**
 * Which goal governs a stretch of time, and what it asks for over it.
 *
 * The server's GoalCalculator.cs holds the same rule, and the three run the
 * cases in goal-target.cases.json beside this file: the «goal reached» push,
 * the day's summary, the dashboard tile, the statistics page and the phone's
 * card all read one figure.
 *
 * A range is cut into whole periods of a kind: days, seven-day blocks from its
 * first day, calendar months or calendar years. Each block takes the goal
 * pinned to a date inside it, or else the standing goal of that kind, and the
 * range asks for the sum of its blocks. A block with neither leaves the kind
 * with no target over that range, rather than a sum of a part of it. The
 * largest kind the range divides into and has a target wins: a whole year
 * reads a yearly goal before twelve monthly ones.
 */

export type GoalPeriod = 'day' | 'week' | 'month' | 'year';

/** What the rule needs of a goal: the server's GoalItemDto has these and more. */
export interface GoalLike {
  period: string;
  amount: number;
  /** The first day of the period it is pinned to, or null for the standing goal. */
  anchor: string | null;
}

/** The goal over a range: the kind that governs it, what that asks for, and the goal itself where one covers every block. */
export interface GoalTarget<G extends GoalLike = GoalLike> {
  period: GoalPeriod;
  target: number;
  goal: G | null;
}

/** Largest first: a range that is a whole year is read by a yearly goal before monthly ones. */
const ORDER: GoalPeriod[] = ['year', 'month', 'week', 'day'];

const DAY = 86_400_000;

const dayOf = (key: string): number => {
  const [year, month, day] = key.split('-').map(Number);

  return Date.UTC(year, month - 1, day) / DAY;
};

const keyOf = (day: number): string => new Date(day * DAY).toISOString().slice(0, 10);

const lastOfMonth = (year: number, month: number): number => new Date(Date.UTC(year, month, 0)).getUTCDate();

/** The range as whole blocks of one kind, or null where it does not divide into them. */
function blocks(period: GoalPeriod, from: string, to: string): [string, string][] | null {
  const first = dayOf(from);
  const last = dayOf(to);

  if (!(first <= last)) return null;

  const out: [string, string][] = [];

  if (period === 'day' || period === 'week') {
    const length = period === 'day' ? 1 : 7;

    if ((last - first + 1) % length !== 0) return null;

    for (let day = first; day <= last; day += length) out.push([keyOf(day), keyOf(day + length - 1)]);

    return out;
  }

  const [fromYear, fromMonth, fromDay] = from.split('-').map(Number);
  const [toYear, toMonth, toDay] = to.split('-').map(Number);

  if (period === 'month') {
    if (fromDay !== 1 || toDay !== lastOfMonth(toYear, toMonth)) return null;

    for (let index = fromYear * 12 + fromMonth - 1; index <= toYear * 12 + toMonth - 1; index++) {
      const year = Math.floor(index / 12);
      const month = (index % 12) + 1;
      const pad = `${month}`.padStart(2, '0');

      out.push([`${year}-${pad}-01`, `${year}-${pad}-${lastOfMonth(year, month)}`]);
    }

    return out;
  }

  if (fromMonth !== 1 || fromDay !== 1 || toMonth !== 12 || toDay !== 31) return null;

  for (let year = fromYear; year <= toYear; year++) out.push([`${year}-01-01`, `${year}-12-31`]);

  return out;
}

/** The goal of a kind for one block: the one pinned to a date inside it, else the standing one. */
export function goalIn<G extends GoalLike>(goals: readonly G[], period: GoalPeriod, from: string, to: string): G | null {
  let standing: G | null = null;

  for (const goal of goals) {
    if (goal.period !== period) continue;

    if (goal.anchor === null) {
      standing = goal;
    } else if (goal.anchor >= from && goal.anchor <= to) {
      return goal;
    }
  }

  return standing;
}

/** Kopecks, so a sum of blocks reads as the server's decimal sum does. */
const kopecks = (value: number): number => Math.round(value * 100) / 100;

/** What goals of one kind ask for over a range, or null where the range is not whole blocks of it or a block has no goal. */
export function targetOver<G extends GoalLike>(
  goals: readonly G[],
  period: GoalPeriod,
  from: string,
  to: string,
): GoalTarget<G> | null {
  const parts = blocks(period, from, to);

  if (parts === null) return null;

  let target = 0;
  let only: G | null | undefined;

  for (const [start, end] of parts) {
    const goal = goalIn(goals, period, start, end);

    if (goal === null) return null;

    target += goal.amount;
    only = only === undefined || only === goal ? goal : null;
  }

  return { period, target: kopecks(target), goal: only ?? null };
}

/** The goal that governs a range, and what it asks for over it, or null where none does. */
export function goalOver<G extends GoalLike>(goals: readonly G[], from: string, to: string): GoalTarget<G> | null {
  for (const period of ORDER) {
    const found = targetOver(goals, period, from, to);

    if (found !== null) return found;
  }

  return null;
}
