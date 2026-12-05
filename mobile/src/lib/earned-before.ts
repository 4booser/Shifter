import type { Conversion } from './types';

interface Earned {
  total_earned: number;
  conversion?: Conversion | null;
}

/**
 * The rate each currency came to over a period: what its places were
 * converted to, over what they earned. A period converted month by month has
 * no single rate, and this is the one its total works out at.
 */
const ratesOf = (conversion: Conversion): Map<string, number> => {
  const sums = new Map<string, { earned: number; converted: number }>();

  for (const place of conversion.by_location) {
    // A negative total — deductions past what was earned — still carries the
    // rate it was converted at; only nothing at all has no rate to read.
    if (place.converted === null || place.earned === 0) continue;

    const sum = sums.get(place.currency) ?? { earned: 0, converted: 0 };

    sum.earned += place.earned;
    sum.converted += place.converted;
    sums.set(place.currency, sum);
  }

  return new Map(
    [...sums].filter(([, sum]) => sum.earned !== 0).map(([code, sum]) => [code, sum.converted / sum.earned]),
  );
};

/**
 * What an earlier period earned, in the base currency, at the rates this
 * period was converted at, so the change between the two is the work and not
 * the hryvnia moving between them. A currency this period did not earn in
 * keeps the earlier period's own rate; a range in one currency has no rates to
 * hold and is its own total.
 */
export const earnedBefore = (before: Earned, now: Earned): number => {
  if (!before.conversion) return before.total_earned;
  if (!now.conversion || now.conversion.base_currency !== before.conversion.base_currency) {
    return before.conversion.total_earned;
  }

  const rates = ratesOf(now.conversion);
  let total = 0;

  for (const place of before.conversion.by_location) {
    // Money the bank had no rate for is outside the earlier total, and stays out.
    if (place.converted === null) continue;

    const rate = rates.get(place.currency);

    total += rate === undefined ? place.converted : place.earned * rate;
  }

  return Math.round(total * 100) / 100;
};
