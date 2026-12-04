import { describe, expect, it } from 'vitest';

import { formatHours, roundHours } from '@/lib/i18n/hours';

describe('formatHours', () => {
  it('keeps the half hour a 10:00–17:30 shift is worth', () => {
    expect(formatHours(7.5, 'ru')).toBe('7,5');
    expect(formatHours(7.5, 'uk')).toBe('7,5');
    expect(formatHours(7.5, 'en')).toBe('7.5');
  });

  it('settles the float a month of halves adds up to', () => {
    expect(formatHours(113.99999999999999, 'ru')).toBe('114');
    expect(roundHours(113.99999999999999)).toBe(114);
  });

  it('groups thousands the reader’s way', () => {
    expect(formatHours(2512, 'ru')).toBe('2 512');
    expect(formatHours(2512.04, 'en')).toBe('2,512');
  });

  it('stops at a tenth', () => {
    expect(formatHours(6.66, 'ru')).toBe('6,7');
    expect(formatHours(0, 'ru')).toBe('0');
  });
});
