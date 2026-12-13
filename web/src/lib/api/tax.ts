'use client';

import type * as Wire from '@/lib/api/schema';

import { todayKey } from '../calendar/calendar-date';
import { api } from './http';

const API = '/shifter/v1/tax';

/**
 * Somebody's own tax arrangement, in their own numbers. A null percent means
 * the arrangement has no percentage, which is not zero per cent; basis "paid"
 * counts money that arrived, "earned" what the shifts came to.
 */
export type TaxProfile = Wire.TaxProfileReadDto;

/**
 * The year's reading: TaxReadingDto, or NoTaxProfileDto where nothing has
 * been entered for the year, whose null profile is not an empty one and which
 * carries nothing else. Read here as one shape, the figures absent from the
 * second, and the currencies from a server older than them.
 *
 * limit_used is the share of their own stated ceiling, 0..1, and limit_on
 * roughly when it is reached at the pace so far; fell_back_to_earned says
 * they asked for money received and have recorded none. Currency is what the
 * income, the tax and the share are counted in; currencies is every one the
 * year's money came in, more than one meaning part of it was converted;
 * unconverted those with no rate, whose money is left out of the income, and
 * then the share of the ceiling is not given.
 */
export interface TaxReading extends Wire.NoTaxProfileDto, Partial<Omit<Wire.TaxReadingDto, 'profile'>> {}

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

/**
 * The year's reading, asked with the person's own date.
 *
 * The months already charged are counted up to `today`, and a server left to
 * its own clock reads UTC: in Kyiv the first two or three hours of every month
 * came out a month of contributions short, and the first night of January
 * showed the new year as nothing at all.
 */
export function taxReadPath(year: number, base?: string, today: string = todayKey()): string {
  const query = new URLSearchParams({ today });

  if (base) query.set('base', base);

  return `${API}/${year}?${query.toString()}`;
}

/** Last year's arrangement as the starting point for this one: the same figures, under the new year. */
export function taxDraftFrom(previous: TaxProfile, year: number): TaxProfile {
  return { ...previous, year };
}

/** An arrangement with nothing entered, for the year on screen. */
export function emptyTaxDraft(year: number): TaxProfile {
  return {
    name: '',
    year,
    percent: null,
    fixed_monthly: null,
    social_monthly: null,
    annual_limit: null,
    basis: 'paid',
  };
}

export const taxApi = {
  /** In the currency the app shows money in; the server counts in hryvnia when none is given. */
  read: (year: number, base?: string) => api<TaxReading>(taxReadPath(year, base)),
  save: (profile: TaxProfile) => api<void>(API, { method: 'PUT', body: profile }),
  remove: (year: number) => api<void>(`${API}/${year}`, { method: 'DELETE' }),
};
