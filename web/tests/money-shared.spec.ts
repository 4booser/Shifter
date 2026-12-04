/* The cases the server and both clients are held to, run through the web's own formatters. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { DEFAULT_STYLE, fractionDigits, MoneyStyle, moneyText, styleIn } from '@/lib/money/money';
import { formatMoney, formatMoneyIn } from '@/lib/settings/money';
import { moneyParams, moneyQuery } from '@/lib/settings/money-params';
import { DEFAULT_SETTINGS, Settings } from '@/lib/settings/settings';

interface MoneyCase {
  name: string;
  value: number;
  style?: Partial<MoneyStyle>;
  currency?: string;
  base?: string;
  text: string;
}

const { cases } = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/money/money.cases.json'), 'utf8'),
) as { cases: MoneyCase[] };

/** The settings a person would have picked to get this style. */
const settingsOf = (style: MoneyStyle): Settings => ({
  ...DEFAULT_SETTINGS,
  currency: style.mark,
  currencyBefore: style.before,
  moneyDecimals: style.decimals as Settings['moneyDecimals'],
  groupThousands: style.group,
  language: style.language as Settings['language'],
  hideAmounts: false,
});

describe('the shared money cases', () => {
  it.each(cases.map((entry) => [entry.name, entry] as const))('%s', (_, entry) => {
    const style = { ...DEFAULT_STYLE, ...entry.style };
    const own = styleIn(entry.currency, style, entry.base);

    expect(moneyText(entry.value, own)).toBe(entry.text);

    // And through the page's formatters: the person's own money by the
    // settings, a currency of its own by its code.
    const shown = own === style
      ? formatMoney(settingsOf(style), entry.value)
      : formatMoneyIn(settingsOf(style), own.mark, entry.value);

    expect(shown).toBe(entry.text);
  });

  it('the default settings write money the way the default style does', () => {
    expect(formatMoney({ ...DEFAULT_SETTINGS, language: 'ru' }, 842.8)).toBe(moneyText(842.8, DEFAULT_STYLE));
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

describe('moneyQuery', () => {
  it('tells the server how the page writes money, the base currency included', () => {
    const settings: Settings = {
      ...DEFAULT_SETTINGS,
      currency: 'zł',
      currencyBefore: false,
      moneyDecimals: 0,
      groupThousands: true,
      baseCurrency: 'PLN',
    };

    expect(moneyQuery(settings)).toBe('mark=z%C5%82&before=false&decimals=0&group=true&base=PLN');
    expect(moneyParams(settings)).toEqual({ mark: 'zł', before: false, decimals: 0, group: true, base: 'PLN' });
  });
});
