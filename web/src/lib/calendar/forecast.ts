import { CalendarDayData, DaysResponse } from './models';
import { keysBetween, todayKey } from './calendar-date';

/**
 * Money of a range beyond its days' own: the weekly and monthly wage and the
 * overtime, which the days carry beside `earned`. `earned` is what of it the
 * worked shifts have already brought; `planned` is the wage still to come
 * with the shifts booked ahead.
 */
export interface OutsideMoney {
  earned: number;
  planned: number;
}

const NOTHING_OUTSIDE: OutsideMoney = { earned: 0, planned: 0 };

export interface Forecast {
  /** Days in the period that have already passed, inclusive of today. */
  elapsed: number;
  remaining: number;
  /** Earned so far, from days up to and including today. */
  earnedSoFar: number;
  /** Money already on the calendar as planned shifts still ahead. */
  plannedAhead: number;
  /** Straight-line projection from the pace so far. */
  runRate: number;
  /** Earned so far plus what is already booked in — the conservative figure. */
  withPlanned: number;
  /** The two combined: booked shifts plus pace on the days still empty. */
  projected: number;
  /** Average per elapsed calendar day. */
  perDay: number;
  /** Whether the period is still running; a finished one has no forecast. */
  live: boolean;
  /** The projection with the month's own history applied, and null where there is not enough of it. */
  seasonal: number | null;
  /** The money no day carries, already inside earnedSoFar and plannedAhead. */
  outside: OutsideMoney;
}

/**
 * Projects a period forward.
 *
 * The one rule for «by the end of the month», held to the same cases as the
 * server's copy (shared/forecast/forecast.cases.json): what is earned so far,
 * plus what is booked from today on, plus the pace so far on the days still
 * empty. The pace is read off the days alone; a wage arrives with the shifts
 * it is shared between, not with an empty Tuesday.
 */
export function forecastFor(
  days: CalendarDayData[],
  from: string,
  to: string,
  /** Days covered by leave or sickness — outside the pace in both directions. */
  awayDays: ReadonlySet<string> = new Set(),
  /** How this month usually compares with a typical one, from the person's own years. */
  season: number | null = null,
  { outside = NOTHING_OUTSIDE, today = todayKey() }: { outside?: OutsideMoney; today?: string } = {},
): Forecast {
  const everything = keysBetween(from, to);
  const byDate = new Map(days.map((day) => [day.date, day]));

  // A fortnight of leave is not a fortnight of laziness: counting it as a zero-earning day would slander the…
  const all = everything.filter((key) => !awayDays.has(key) || (byDate.get(key)?.earned ?? 0) > 0);

  const past = all.filter((key) => key <= today);
  const future = all.filter((key) => key > today);

  const earnedOnDays = past.reduce(
    (total, key) => total + (byDate.get(key)?.earned ?? 0),
    0,
  );
  const earnedSoFar = earnedOnDays + outside.earned;

  // Today counts as still ahead for anything booked on it.
  const ahead = all.filter((key) => key >= today);

  const plannedAhead = ahead.reduce(
    (total, key) => total + (byDate.get(key)?.planned ?? 0),
    0,
  ) + outside.planned;

  const elapsed = past.length;
  const remaining = future.length;
  const perDay = elapsed === 0 ? 0 : earnedOnDays / elapsed;

  // Only days with nothing booked get the pace applied; the rest already have
  // a real number attached to them.
  const emptyAhead = future.filter((key) => {
    const day = byDate.get(key);

    return day === undefined || (day.planned === 0 && day.earned === 0);
  }).length;

  return {
    elapsed,
    remaining,
    earnedSoFar,
    plannedAhead,
    runRate: perDay * all.length,
    withPlanned: earnedSoFar + plannedAhead,
    projected: earnedSoFar + plannedAhead + perDay * emptyAhead,
    // The correction lands only on the days with nothing on them.
    seasonal:
      season === null
        ? null
        : earnedSoFar + plannedAhead + perDay * emptyAhead * season,
    perDay,
    // A period with work booked on its last day is still live: there is
    // something left to happen, even if no whole day remains after it.
    live: (remaining > 0 || plannedAhead > 0) && elapsed > 0,
    outside,
  };
}

/**
 * The money of a range that its days do not carry, read off the range's own
 * totals: whatever the headline holds beyond the sum of the days.
 *
 * The planned part is the wage of the shifts still booked; it cannot be less
 * than nothing, whatever a kopeck of rounding says.
 */
export function outsideMoney(summary: DaysResponse): OutsideMoney {
  const earned = summary.days.reduce((total, day) => total + day.earned, 0);
  const planned = summary.days.reduce((total, day) => total + day.planned, 0);

  return {
    earned: summary.total_earned - earned,
    planned: Math.max(0, summary.planned_earned - planned),
  };
}

/** The days of leave and sickness a range's events cover. */
export function awayDaysOf(summary: DaysResponse): Set<string> {
  const away = new Set<string>();

  for (const event of summary.events) {
    if (event.kind !== 'vacation' && event.kind !== 'sick') continue;

    for (const key of keysBetween(event.start_date, event.end_date)) away.add(key);
  }

  return away;
}

/**
 * The forecast of a range from its whole response: the days, the money no day
 * carries and the leave inside it. What the dashboard tile, the statistics and
 * the day's summary all say for a month, so they say one figure.
 */
export function forecastOfRange(
  summary: DaysResponse,
  from: string,
  to: string,
  season: number | null = null,
  today: string = todayKey(),
): Forecast {
  return forecastFor(summary.days, from, to, awayDaysOf(summary), season, { outside: outsideMoney(summary), today });
}

export interface PaceToGoal {
  /** Still needed to reach the goal. */
  needed: number;
  /** Per remaining day, to land exactly on it. */
  perDay: number;
  /** How the current pace compares with the pace required. */
  ahead: boolean;
  reachable: boolean;
}

export function paceToGoal(forecast: Forecast, goal: number | null): PaceToGoal | null {
  if (goal === null || goal <= 0 || forecast.remaining === 0) return null;

  const needed = Math.max(0, goal - forecast.earnedSoFar);

  return {
    needed,
    perDay: needed / forecast.remaining,
    ahead: forecast.projected >= goal,
    // A day cannot realistically carry more than a couple of full shifts.
    reachable: needed / forecast.remaining <= forecast.perDay * 3,
  };
}

/** Cumulative points for the days already past, then the projected tail. */
export function projectionSeries(
  days: CalendarDayData[],
  from: string,
  to: string,
  forecast: Forecast,
  awayDays: ReadonlySet<string> = new Set(),
): { label: string; value: number }[] {
  const today = todayKey();
  const byDate = new Map(days.map((day) => [day.date, day]));
  // The days the forecast itself counts, so the line ends on its figure: a
  // week of leave ahead gets no pace, and the chart drew it a week of pay.
  const all = keysBetween(from, to).filter((key) => !awayDays.has(key) || (byDate.get(key)?.earned ?? 0) > 0);

  // The wage still to come lands with today's point: it belongs to no one day,
  // and the line has to end where the forecast does.
  let running = forecast.earnedSoFar + forecast.outside.planned;
  const points: { label: string; value: number }[] = [];

  for (const key of all) {
    if (key < today) continue;

    const day = byDate.get(key);

    if (key === today) {
      // The line starts at today, and it starts with whatever is still booked for tonight.
      running += day?.planned ?? 0;

      points.push({ label: key.slice(8), value: running });

      continue;
    }

    // A booked shift contributes its own amount; an empty day gets the pace.
    running += day === undefined || (day.planned === 0 && day.earned === 0) ? forecast.perDay : day.planned;

    points.push({ label: key.slice(8), value: running });
  }

  return points;
}
