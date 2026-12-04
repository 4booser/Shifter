import { describe, expect, it } from 'vitest';

import { taxCurrencyNotice, taxShowsCeiling } from '@/lib/api/tax';

const profile = {
  name: 'ФОП 3',
  year: 2026,
  percent: 5,
  fixed_monthly: null,
  social_monthly: null,
  annual_limit: 10_091_049,
  basis: 'paid',
};

describe('the tax card and currencies', () => {
  it('says nothing when the year is in one currency', () => {
    expect(taxCurrencyNotice({ profile, currency: 'UAH', currencies: ['UAH'], unconverted: [] })).toEqual({ kind: 'none' });
  });

  it('says what was converted into what when money came in another currency', () => {
    expect(taxCurrencyNotice({ profile, currency: 'UAH', currencies: ['KZT', 'PLN', 'UAH'], unconverted: [] })).toEqual({
      kind: 'converted',
      currency: 'UAH',
      from: ['KZT', 'PLN'],
    });
  });

  it('names the money it could not convert, and then shows no share of the ceiling', () => {
    const reading = {
      profile,
      currency: 'UAH',
      currencies: ['MNT', 'PLN'],
      unconverted: ['MNT'],
      // An older server would still send a share; the card does not draw it.
      limit_used: 0.0004,
    };

    expect(taxCurrencyNotice(reading)).toEqual({ kind: 'unconverted', currency: 'UAH', codes: ['MNT'] });
    expect(taxShowsCeiling(reading)).toBe(false);
  });

  it('draws the ceiling when everything was counted', () => {
    expect(taxShowsCeiling({ profile, currency: 'UAH', currencies: ['PLN'], unconverted: [], limit_used: 0.4 })).toBe(true);
    expect(taxShowsCeiling({ profile, limit_used: null })).toBe(false);
  });

  it('reads an older server, which sends no currencies at all, as nothing to say', () => {
    expect(taxCurrencyNotice({ profile, income: 1_000, limit_used: 0.1 })).toEqual({ kind: 'none' });
    expect(taxShowsCeiling({ profile, income: 1_000, limit_used: 0.1 })).toBe(true);
  });
});
