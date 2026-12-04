import { describe, expect, it } from 'vitest';

import { dayAmountProblem, MAX_AMOUNT, takingsProblem } from '@/lib/money-limits';

const day = { tips: null, tips_cash: null, tip_pool: null, deductions: null };

describe('the day’s money boxes before they are sent', () => {
  it('lets an ordinary day through', () => {
    expect(dayAmountProblem({ ...day, tips: 450, deductions: 80 })).toBeNull();
    expect(dayAmountProblem({ ...day, tips: MAX_AMOUNT })).toBeNull();
  });

  it('holds back twenty nines typed into the tips', () => {
    expect(dayAmountProblem({ ...day, tips: 1e20 })).toBe('Сумма не может быть больше 100 000 000.');
    expect(dayAmountProblem({ ...day, tip_pool: MAX_AMOUNT + 1 })).toBe('Сумма не может быть больше 100 000 000.');
  });

  it('holds back a minus', () => {
    expect(dayAmountProblem({ ...day, tips: -500 })).toBe('Сумма не может быть отрицательной.');
    expect(dayAmountProblem({ ...day, deductions: -1 })).toBe('Сумма не может быть отрицательной.');
  });

  it('holds back a shift’s takings past the bound, which the server refuses the same', () => {
    const shift = (revenue: number | null) => ({ revenue });

    expect(dayAmountProblem({ ...day, shifts: [shift(12_000), shift(1e20)] })).toBe('Сумма не может быть больше 100 000 000.');
    expect(dayAmountProblem({ ...day, shifts: [shift(MAX_AMOUNT), shift(null)] })).toBeNull();
    expect(takingsProblem(MAX_AMOUNT + 1)).toBe('Сумма не может быть больше 100 000 000.');
    expect(takingsProblem(null)).toBeNull();
  });
});
