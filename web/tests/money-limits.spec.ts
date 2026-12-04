import { describe, expect, it } from 'vitest';

import {
  MAX_AMOUNT,
  TOO_LARGE,
  amountProblem,
  anyAmountProblem,
  dayAmountProblems,
  firstAmountProblem,
} from '@/lib/calendar/money-limits';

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

    expect(problems).toEqual({ tips: 'Tips cannot be negative.', tipsCash: null, tipPool: null, deductions: null, takings: {} });
    expect(anyAmountProblem(problems)).toBe(true);
    expect(anyAmountProblem(dayAmountProblems({ tips: 450, tips_cash: 100, tip_pool: null, deductions: null }))).toBe(false);
  });

  it('holds back a shift’s takings past the bound, under that shift’s box', () => {
    // The takings go out in the same save and the server bounds them too: a
    // till's worth of nines was sent and refused a screen away from the box.
    const day = {
      tips: 450,
      tips_cash: null,
      tip_pool: null,
      deductions: null,
      shifts: [
        { shift_id: 7, revenue: 12_000 },
        { shift_id: 9, revenue: MAX_AMOUNT + 1 },
        { shift_id: 11, revenue: null },
      ],
    };
    const problems = dayAmountProblems(day);

    expect(problems.takings).toEqual({ 9: TOO_LARGE });
    expect(anyAmountProblem(problems)).toBe(true);
    expect(firstAmountProblem(problems)).toBe(TOO_LARGE);

    // Up to the bound, and no takings at all, go through as before.
    expect(anyAmountProblem(dayAmountProblems({ ...day, shifts: [{ shift_id: 9, revenue: MAX_AMOUNT }] }))).toBe(false);
    expect(firstAmountProblem(dayAmountProblems({ ...day, shifts: [{ shift_id: 9, revenue: null }] }))).toBeNull();
  });
});
