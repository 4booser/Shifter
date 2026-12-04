/* The cases the server and both clients are held to, run through the one TypeScript copy. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { GoalLike, GoalPeriod, goalIn, goalOver, targetOver } from '@/lib/goals/goal-target';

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
  it('are enough to hold three copies to', () => {
    expect(cases.length).toBeGreaterThanOrEqual(15);
  });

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

describe('goalIn', () => {
  it('takes the pin inside the block over the standing goal, whichever comes first', () => {
    const standing = { period: 'month', amount: 30000, anchor: null };
    const pinned = { period: 'month', amount: 45000, anchor: '2026-12-01' };

    expect(goalIn([standing, pinned], 'month', '2026-12-01', '2026-12-31')).toBe(pinned);
    expect(goalIn([pinned, standing], 'month', '2026-12-01', '2026-12-31')).toBe(pinned);
    expect(goalIn([pinned, standing], 'month', '2026-11-01', '2026-11-30')).toBe(standing);
    expect(goalIn([pinned], 'week', '2026-12-01', '2026-12-31')).toBeNull();
  });

  it('reads three months with one pinned as their sum, not the pin three times', () => {
    const goals = [
      { period: 'month', amount: 30000, anchor: null },
      { period: 'month', amount: 45000, anchor: '2026-12-01' },
    ];

    expect(goalOver(goals, '2026-10-01', '2026-12-31')?.target).toBe(105000);
  });
});
