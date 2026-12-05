/* The cases the server and both clients are held to, run through the phone's own formatters. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it, vi } from 'vitest';

vi.mock('@/lib/eye', () => ({ eyeShut: () => false }));

const { DEFAULT_STYLE, moneyText, styleIn } = await import('@/lib/money');
const { money, moneyIn } = await import('@/lib/types');

interface MoneyCase {
  name: string;
  value: number;
  style?: Partial<typeof DEFAULT_STYLE>;
  currency?: string;
  base?: string;
  text: string;
}

const { cases } = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/money/money.cases.json'), 'utf8'),
) as { cases: MoneyCase[] };

describe('the shared money cases', () => {
  it.each(cases.map((entry) => [entry.name, entry] as const))('%s', (_, entry) => {
    const style = { ...DEFAULT_STYLE, ...entry.style };

    expect(moneyText(entry.value, styleIn(entry.currency, style, entry.base))).toBe(entry.text);

    // The phone has only the default style: its own two formatters write
    // those cases the site writes at its default settings.
    if (entry.style === undefined && entry.base === undefined) {
      const own = styleIn(entry.currency, style);

      expect(own === style ? money(entry.value) : moneyIn(own.mark, entry.value)).toBe(entry.text);
    }
  });

  it('writes a sum as the site does at its default settings', () => {
    expect(money(842.8)).toBe('₴842,80');
    expect(money(1495)).toBe('₴1 495');
    expect(moneyIn('PLN', -640)).toBe('−640 PLN');
  });
});

describe('the shared rule on the animation thread', () => {
  it('marks every function a counter would call as a worklet', async () => {
    // Reanimated moves only functions marked 'worklet' to the UI thread; an
    // unmarked one called from an animated counter crashes the app there.
    const rule = await import('@/lib/money');

    for (const fn of [rule.moneyText, rule.amountText, rule.fractionDigits, rule.styleIn]) {
      expect(fn.toString()).toContain('worklet');
    }
  });
});
