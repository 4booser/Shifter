import type * as Wire from '@/lib/api-schema';
import { targetOver } from '@/lib/goal-target';

/** A goal as GET /goals lists it, as much of it as the phone reads. */
export type Goal = Pick<Wire.GoalItemDto, 'id' | 'period' | 'amount' | 'anchor'>;

/**
 * The monthly goal over the month on screen, by the rule the site's meter and
 * the «goal reached» push read: one pinned to that month, else the standing
 * one. The first monthly goal in the list stood in for it before, and the
 * server lists pinned goals first, so a goal set for another month showed.
 */
export const monthGoal = <G extends Goal>(rows: readonly G[], from: string, to: string): G | null =>
  targetOver(rows, 'month', from, to)?.goal ?? null;
