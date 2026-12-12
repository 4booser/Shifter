/* The cases the server and both clients are held to, run through the one TypeScript copy. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { DEFAULT_STYLE, MoneyStyle, fractionDigits, moneyText, styleIn } from '../money/money';

interface MoneyCase {
  name: string;
  value: number;
  style?: Partial<MoneyStyle>;
  currency?: string;
  base?: string;
  text: string;
}

const { cases } = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../money/money.cases.json'), 'utf8'),
) as { cases: MoneyCase[] };

describe('the shared money cases', () => {
  it('has cases to run', () => {
    expect(cases.length).toBeGreaterThan(10);
  });

  it.each(cases.map((entry) => [entry.name, entry] as const))('%s', (_, entry) => {
    const style = { ...DEFAULT_STYLE, ...entry.style };

    expect(moneyText(entry.value, styleIn(entry.currency, style, entry.base))).toBe(entry.text);
  });
});

describe('fractionDigits', () => {
  it('gives the animated figure all the kopecks or none', () => {
    expect(fractionDigits(842.8, 2)).toBe(2);
    expect(fractionDigits(1495, 2)).toBe(0);
    expect(fractionDigits(999.999, 2)).toBe(0);
    expect(fractionDigits(842.8, 0)).toBe(0);
  });
});
