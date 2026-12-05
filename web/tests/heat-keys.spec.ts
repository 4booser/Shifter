import { describe, expect, it } from 'vitest';

import { heatEntry, heatTarget } from '@/lib/stats/heat-keys';
import { heatGrid } from '@/lib/stats/year-heat';

/**
 * The year's heat grid as one tab stop, walked with the arrows: a week is a
 * column, so left and right move a week and up and down a day.
 */
const days = heatGrid([], '2026-12-03').weeks.flat().map((cell) => cell.date);

describe('the heat grid from the keyboard', () => {
  it('moves a week sideways and a day up or down', () => {
    expect(heatTarget(days, '2026-11-18', 'ArrowLeft')).toBe('2026-11-11');
    expect(heatTarget(days, '2026-11-18', 'ArrowRight')).toBe('2026-11-25');
    expect(heatTarget(days, '2026-11-18', 'ArrowUp')).toBe('2026-11-17');
    expect(heatTarget(days, '2026-11-18', 'ArrowDown')).toBe('2026-11-19');
  });

  it('crosses from Sunday into the next column', () => {
    expect(heatTarget(days, '2026-11-22', 'ArrowDown')).toBe('2026-11-23');
  });

  it('goes to either end with Home and End', () => {
    expect(heatTarget(days, '2026-11-18', 'Home')).toBe([...days].sort()[0]);
    expect(heatTarget(days, '2026-11-18', 'End')).toBe([...days].sort().at(-1));
  });

  it('stays put at the edge and ignores every other key', () => {
    const first = [...days].sort()[0];

    expect(heatTarget(days, first, 'ArrowLeft')).toBeNull();
    expect(heatTarget(days, first, 'ArrowUp')).toBeNull();
    expect(heatTarget(days, '2026-11-18', 'Enter')).toBeNull();
    expect(heatTarget(days, '2026-11-18', 'a')).toBeNull();
  });

  it('enters on the day picked, or else on today rather than a day still ahead', () => {
    expect(heatEntry(days, '2026-05-04', '2026-12-03')).toBe('2026-05-04');
    expect(heatEntry(days, null, '2026-12-03')).toBe('2026-12-03');
    expect(heatEntry(days, 'not-a-day', '2026-12-03')).toBe('2026-12-03');
    expect(heatEntry([], null, '2026-12-03')).toBeNull();
  });
});
