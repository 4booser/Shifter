import { describe, expect, it } from 'vitest';

import { MAX_AMOUNT, TOO_LARGE, amountProblem, anyAmountProblem, dayAmountProblems } from '@/lib/calendar/money-limits';

describe('a money box before it is sent', () => {
  it('lets an ordinary figure and nought through', () => {
    expect(amountProblem(null, 'Tips cannot be negative.')).toBeNull();
    expect(amountProblem(0, 'Amount cannot be negative.')).toBeNull();
    expect(amountProblem(MAX_AMOUNT, 'Tips cannot be negative.')).toBeNull();
  });

  it('holds back what the server would refuse, in the server’s own words', () => {
    expect(amountProblem(1e20, 'Tips cannot be negative.')).toBe(TOO_LARGE);
    expect(amountProblem(MAX_AMOUNT + 0.01, 'Tips cannot be negative.')).toBe(TOO_LARGE);
    expect(amountProblem(Number.POSITIVE_INFINITY, 'Tips cannot be negative.')).toBe(TOO_LARGE);
    expect(amountProblem(-500, 'Tips cannot be negative.')).toBe('Tips cannot be negative.');
  });

  it('names the box on a day that has one wrong', () => {
    const problems = dayAmountProblems({ tips: -500, tips_cash: null, tip_pool: null, deductions: 80 });

    expect(problems).toEqual({ tips: 'Tips cannot be negative.', tipsCash: null, tipPool: null, deductions: null });
    expect(anyAmountProblem(problems)).toBe(true);
    expect(anyAmountProblem(dayAmountProblems({ tips: 450, tips_cash: 100, tip_pool: null, deductions: null }))).toBe(false);
  });
});
