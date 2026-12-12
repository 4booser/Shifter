import { describe, expect, it } from 'vitest';

import { buildRunway } from '@/lib/mono/runway';

describe('the runway', () => {
  const base = {
    balance: 10_000,
    usualPerDay: 500,
    charges: [],
    incomes: [],
    from: '2026-09-01',
    horizon: 10,
  };

  it('walks the balance down by the ordinary day', () => {
    const runway = buildRunway(base)!;

    expect(runway.days[0]).toMatchObject({ day: '2026-09-01', balance: 9_500 });
    expect(runway.days[9]).toMatchObject({ day: '2026-09-10', balance: 5_000 });
  });

  it('lands a charge on its own date, named', () => {
    const runway = buildRunway({
      ...base,
      charges: [{ name: 'Аренда', amount: 8_000, on: '2026-09-05' }],
    })!;

    const rentDay = runway.days.find((day) => day.day === '2026-09-05')!;

    expect(rentDay.balance).toBe(10_000 - 5 * 500 - 8_000);
    expect(rentDay.events).toEqual([{ name: 'Аренда', amount: -8_000 }]);
  });

  it('lands the wage where the reconciliation says it lands', () => {
    const runway = buildRunway({
      ...base,
      charges: [{ name: 'Аренда', amount: 9_000, on: '2026-09-03' }],
      incomes: [{ name: 'Бар', amount: 20_000, on: '2026-09-07' }],
    })!;

    expect(runway.dry).toBe('2026-09-03');
    expect(runway.thinnest.day).toBe('2026-09-06');
    expect(runway.days.at(-1)!.balance).toBeGreaterThan(0);
  });

  it('finds the thinnest day of a stretch that holds', () => {
    const runway = buildRunway({
      ...base,
      incomes: [{ name: 'Бар', amount: 15_000, on: '2026-09-06' }],
    })!;

    expect(runway.dry).toBeNull();
    // The day before the wage is the pinch.
    expect(runway.thinnest.day).toBe('2026-09-05');
    expect(runway.thinnest.balance).toBe(10_000 - 5 * 500);
  });

  it('refuses to forecast from nothing', () => {
    // A flat line at today's balance is the number repeated, not a forecast —
    // drawing it would dress ignorance as stability.
    expect(buildRunway({ ...base, usualPerDay: 0 })).toBeNull();
    expect(
      buildRunway({
        ...base,
        usualPerDay: 0,
        charges: [{ name: 'Аренда', amount: 8_000, on: '2026-09-05' }],
      }),
    ).not.toBeNull();
  });
});
