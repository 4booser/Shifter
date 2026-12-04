import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';

import { emptyTaxDraft, taxDraftFrom, taxReadPath } from '@/lib/api/tax';

describe('the tax card asks with the person’s own date', () => {
  // Half past midnight on New Year's night in Kyiv is still the 31st of
  // December in UTC, which is the hour the card used to read as a year with
  // nothing charged.
  const zone = process.env.TZ;

  beforeAll(() => {
    process.env.TZ = 'Europe/Kyiv';
  });

  afterAll(() => {
    process.env.TZ = zone;
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('sends the local date, not the server’s UTC one', () => {
    vi.useFakeTimers({ now: new Date('2026-12-31T22:30:00Z') });

    const path = taxReadPath(2027, 'UAH');
    const query = new URLSearchParams(path.split('?')[1]);

    expect(path.startsWith('/shifter/v1/tax/2027?')).toBe(true);
    expect(query.get('today')).toBe('2027-01-01');
    expect(query.get('base')).toBe('UAH');
  });

  it('asks for the year it is given, whatever year the clock says', () => {
    vi.useFakeTimers({ now: new Date('2027-01-15T10:00:00Z') });

    expect(taxReadPath(2026).startsWith('/shifter/v1/tax/2026?')).toBe(true);
    expect(new URLSearchParams(taxReadPath(2026).split('?')[1]).get('today')).toBe('2027-01-15');
  });
});

describe('last year’s arrangement as the start of this one', () => {
  const previous = {
    name: 'ФОП 3',
    year: 2026,
    percent: 5,
    fixed_monthly: null,
    social_monthly: 1902.34,
    annual_limit: 10_091_049,
    basis: 'paid',
  };

  it('keeps every figure and moves it to the new year', () => {
    expect(taxDraftFrom(previous, 2027)).toEqual({ ...previous, year: 2027 });
  });

  it('starts a year without one blank, under that year', () => {
    expect(emptyTaxDraft(2027)).toEqual({
      name: '',
      year: 2027,
      percent: null,
      fixed_monthly: null,
      social_monthly: null,
      annual_limit: null,
      basis: 'paid',
    });
  });
});
