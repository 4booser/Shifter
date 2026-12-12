/*
 * The phone's month card over the shared goal rule. The rule itself, and the
 * cases the server is held to, are run once in shared/tests.
 */
import { describe, expect, it } from 'vitest';

import { monthGoal } from '@/lib/goals';

describe('the month card', () => {
  // As GET /goals lists them: the pinned goal ahead of the standing one.
  const rows = [
    { id: 105, period: 'month', amount: 45000, anchor: '2027-01-01' },
    { id: 104, period: 'month', amount: 30000, anchor: null },
    { id: 7, period: 'week', amount: 5000, anchor: null },
  ];

  it('shows the standing goal in a month with no pin of its own', () => {
    expect(monthGoal(rows, '2026-12-01', '2026-12-31')?.id).toBe(104);
  });

  it('shows the pinned goal in its own month', () => {
    expect(monthGoal(rows, '2027-01-01', '2027-01-31')?.id).toBe(105);
  });

  it('shows nothing where only another month is pinned', () => {
    expect(monthGoal([rows[0], rows[2]], '2026-12-01', '2026-12-31')).toBeNull();
  });
});
