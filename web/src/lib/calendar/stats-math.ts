/** The statistics page's arithmetic, extracted pure so the page stays layout. */

import { keysBetween, weekBounds } from './calendar-date';
import { CalendarDayData, DaysResponse } from './models';

export function delta(now: number, before: number): number | null {
  if (before === 0) return null;

  return ((now - before) / before) * 100;
}

export function median(values: number[]): number {
  if (values.length === 0) return 0;

  const sorted = [...values].sort((a, b) => a - b);
  const middle = Math.floor(sorted.length / 2);

  return sorted.length % 2 === 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
}

/** Earnings bucketed by day/week/month, granularity following range length. */
export function earningsBuckets(
  summary: DaysResponse,
  from: string,
  to: string,
): { grain: 'day' | 'week' | 'month'; data: { label: string; earned: number; planned: number; hours: number }[] } {
  const span = keysBetween(from, to).length;
  const grain = span <= 62 ? 'day' : span <= 240 ? 'week' : 'month';

  if (grain === 'day') {
    const byDate = new Map(summary.days.map((day) => [day.date, day]));

    return {
      grain,
      data: keysBetween(from, to).map((key) => {
        const day = byDate.get(key);

        return { label: key.slice(8), earned: day?.earned ?? 0, planned: day?.planned ?? 0, hours: day?.hours ?? 0 };
      }),
    };
  }

  const buckets = new Map<string, { label: string; earned: number; planned: number; hours: number }>();

  for (const day of summary.days) {
    const label = grain === 'week' ? weekBounds(day.date).from.slice(5) : day.date.slice(0, 7);
    const bucket = buckets.get(label) ?? { label, earned: 0, planned: 0, hours: 0 };

    bucket.earned += day.earned;
    bucket.planned += day.planned;
    bucket.hours += day.hours;
    buckets.set(label, bucket);
  }

  return { grain, data: [...buckets.values()].sort((a, b) => a.label.localeCompare(b.label)) };
}

/** Weekday totals, Monday-first. */
export function weekdayTotals(days: readonly CalendarDayData[]): { name: string; value: number; share: number }[] {
  const totals = new Array(7).fill(0) as number[];

  for (const day of days) {
    const [year, month, dayOfMonth] = day.date.split('-').map(Number);

    totals[(new Date(year, month - 1, dayOfMonth).getDay() + 6) % 7] += day.earned;
  }

  const names = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];
  const top = Math.max(1, ...totals);

  return totals.map((value, index) => ({ name: names[index], value, share: (value / top) * 100 }));
}
