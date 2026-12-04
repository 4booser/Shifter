'use client';

import { api } from './http';

const API = '/shifter/v1/tax';

/** Somebody's own tax arrangement, in their own numbers. */
export interface TaxProfile {
  name: string;
  year: number;
  /** Null means the arrangement has no percentage — which is not zero per cent. */
  percent: number | null;
  fixed_monthly: number | null;
  social_monthly: number | null;
  annual_limit: number | null;
  /** "paid" counts money that arrived; "earned" counts what the shifts came to. */
  basis: string;
}

export interface TaxReading {
  /** Null where nothing has been entered for the year. Not an empty profile. */
  profile: TaxProfile | null;
  income?: number;
  on_income?: number | null;
  flat?: number | null;
  social?: number | null;
  total?: number;
  /** Share of their own stated ceiling, 0..1. */
  limit_used?: number | null;
  /** Roughly when the ceiling is reached at the pace so far. */
  limit_on?: string | null;
  /** They asked for money received and have recorded none. */
  fell_back_to_earned?: boolean;
  /** The currency the income, the tax and the share of the ceiling are counted in. Absent from an older server. */
  currency?: string;
  /** Every currency the year's money came in. More than one means part of it was converted. */
  currencies?: string[];
  /** Currencies with no rate: their money is left out of the income, and the share of the ceiling is not given. */
  unconverted?: string[];
}

/** What the card has to say about currencies: nothing, that money was converted, or that some could not be. */
export type TaxCurrencyNotice =
  | { kind: 'none' }
  | { kind: 'converted'; currency: string; from: string[] }
  | { kind: 'unconverted'; currency: string; codes: string[] };

export function taxCurrencyNotice(reading: TaxReading): TaxCurrencyNotice {
  const currency = reading.currency ?? '';
  const unconverted = reading.unconverted ?? [];

  if (unconverted.length > 0) return { kind: 'unconverted', currency, codes: unconverted };

  const others = (reading.currencies ?? []).filter((code) => code !== currency);

  return others.length > 0 ? { kind: 'converted', currency, from: others } : { kind: 'none' };
}

/** The share of the ceiling, and the day it is reached, mean something only when all of the year's money was counted. */
export function taxShowsCeiling(reading: TaxReading): boolean {
  return reading.limit_used != null && (reading.unconverted ?? []).length === 0;
}

export const taxApi = {
  /** In the currency the app shows money in; the server counts in hryvnia when none is given. */
  read: (year: number, base?: string) =>
    api<TaxReading>(`${API}/${year}${base ? `?base=${encodeURIComponent(base)}` : ''}`),
  save: (profile: TaxProfile) => api<void>(API, { method: 'PUT', body: profile }),
  remove: (year: number) => api<void>(`${API}/${year}`, { method: 'DELETE' }),
};
