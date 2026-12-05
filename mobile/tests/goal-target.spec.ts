/* The cases the server and both clients are held to, run through the one TypeScript copy. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { GoalLike, GoalPeriod, goalOver, targetOver } from '@/lib/goal-target';
import { monthGoal } from '@/lib/goals';

interface GoalCase {
  name: string;
  goals: GoalLike[];
  from: string;
  to: string;
  active: { period: GoalPeriod; target: number; goal: number | null } | null;
  targets: Record<GoalPeriod, number | null>;
}

const { cases } = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/goals/goal-target.cases.json'), 'utf8'),
) as { cases: GoalCase[] };

describe('the shared goal cases', () => {
  it.each(cases.map((entry) => [entry.name, entry] as const))('%s', (_, entry) => {
    const found = goalOver(entry.goals, entry.from, entry.to);

    expect(found).toEqual(
      entry.active === null
        ? null
        : {
            period: entry.active.period,
            target: entry.active.target,
            goal: entry.active.goal === null ? null : entry.goals[entry.active.goal],
          },
    );

    for (const [period, target] of Object.entries(entry.targets)) {
      expect(targetOver(entry.goals, period as GoalPeriod, entry.from, entry.to)?.target ?? null).toBe(target);
    }
  });
});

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
