import { describe, expect, it } from 'vitest';

import { earnedBefore } from '@/lib/earned-before';
import type { Conversion } from '@/lib/types';

const place = (location_id: number, currency: string, earned: number, converted: number | null) => ({
  location_id,
  name: `Place ${location_id}`,
  currency,
  earned,
  converted,
});

const period = (total: number, ...places: Conversion['by_location']) => ({
  total_earned: places.reduce((sum, at) => sum + at.earned, 0),
  conversion: {
    base_currency: 'EUR',
    total_earned: total,
    net_earned: total,
    by_location: places,
    rates: [],
    unconverted: [],
  },
});

describe('the change against an earlier period', () => {
  it('does not move with the rate alone', () => {
    // The same 40 000 hryvnia both months; the hryvnia fell from 45 to 50 to the euro.
    const before = period(888.89, place(1, 'UAH', 40_000, 888.89));
    const now = period(800, place(1, 'UAH', 40_000, 800));

    expect(earnedBefore(before, now)).toBe(800);
  });

  it('still moves with the work', () => {
    const before = period(888.89, place(1, 'UAH', 40_000, 888.89));
    const now = period(1000, place(1, 'UAH', 50_000, 1000));

    expect(earnedBefore(before, now)).toBe(800);
  });

  it('reads the rate a month-by-month period worked out at over all its places in a currency', () => {
    const before = period(1300, place(1, 'UAH', 30_000, 700), place(2, 'UAH', 10_000, 200), place(3, 'EUR', 400, 400));
    const now = period(1400, place(1, 'UAH', 30_000, 600), place(2, 'UAH', 20_000, 400), place(3, 'EUR', 400, 400));

    // 50 000 UAH came to 1 000 EUR now: 1/50, so the earlier 40 000 are 800, and the euros stay euros.
    expect(earnedBefore(before, now)).toBe(1200);
  });

  it('reads the rate of a currency that came to less than nothing this period', () => {
    // Deductions past the earnings: −5 000 hryvnia came to −100 euro, 1/50.
    const before = period(888.89, place(1, 'UAH', 40_000, 888.89));
    const now = period(-100, place(1, 'UAH', -5_000, -100));

    expect(earnedBefore(before, now)).toBe(800);
  });

  it('keeps the earlier rate for a currency this period did not earn in', () => {
    const before = period(1100, place(1, 'UAH', 40_000, 888.89), place(2, 'PLN', 900, 211.11));
    const now = period(800, place(1, 'UAH', 40_000, 800));

    expect(earnedBefore(before, now)).toBe(1011.11);
  });

  it('leaves out money the bank had no rate for', () => {
    const before = period(800, place(1, 'UAH', 40_000, 888.89), place(2, 'XYZ', 500, null));
    const now = period(800, place(1, 'UAH', 40_000, 800));

    expect(earnedBefore(before, now)).toBe(800);
  });

  it('is the plain total where nothing was converted', () => {
    expect(earnedBefore({ total_earned: 12_345 }, { total_earned: 1 })).toBe(12_345);
  });
});
