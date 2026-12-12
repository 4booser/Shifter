import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it, vi } from 'vitest';

import type { MonoStatementItem } from '@/lib/mono/mono';

/*
 * An insight's reason is Russian data written by the shared arithmetic
 * («втрое больше обычного здесь»), and the card drew it as it came: a
 * Ukrainian page said it in Russian. It goes through the dictionary now,
 * which takes it from the table both clients share.
 */
vi.mock('@/lib/i18n', () => ({
  useI18n: () => ({ t: (key: string) => `[${key}]`, n: (count: number) => `${count}`, lang: 'uk' }),
}));
vi.mock('@/lib/settings/money', () => ({ useMoney: () => ({ format: (value: number) => `${value}` }) }));
vi.mock('@/lib/mono/store', () => ({
  useMono: (pick: (state: { rules: []; budgets: [] }) => unknown) => pick({ rules: [], budgets: [] }),
}));

const { SpendOddities } = await import('@/components/bank/spending');

const at = (day: string): number => Math.floor(new Date(`${day}T12:00:00`).getTime() / 1000);

const charge = (day: string, amount: number): MonoStatementItem => ({
  id: `${day}-${amount}`,
  time: at(day),
  description: 'COFFEE',
  mcc: 5814,
  originalMcc: 5814,
  hold: false,
  amount,
  operationAmount: amount,
  currencyCode: 980,
  commissionRate: 0,
  cashbackAmount: 0,
  balance: 100000,
});

describe('the unusual charges card', () => {
  it('says why in the reader’s language', () => {
    const items = [
      ...['2026-08-01', '2026-08-05', '2026-08-09', '2026-08-13'].map((day) => charge(day, -8000)),
      charge('2026-08-20', -60000),
    ];

    const html = renderToStaticMarkup(
      createElement(SpendOddities, { items, from: '2026-08-01', to: '2026-08-31' }),
    );

    expect(html).toContain('[втрое больше обычного здесь]');
    expect(html).not.toMatch(/>втрое больше обычного здесь</);
  });
});
