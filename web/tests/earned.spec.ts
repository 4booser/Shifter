/* The same tests as on the phone, over the same code. */
import { describe, expect, it } from 'vitest';

import { earnedInRange, sumEarned, withParts } from '@/lib/calendar/earned';

describe('what a range of days earned', () => {
  it("is a day's own money with its overtime and wage beside it", () => {
    expect(earnedInRange({ earned: 1_200, overtime: 150, salary: 1_000 })).toBe(2_350);
  });

  it('counts a day the server sent without its parts as its own money', () => {
    expect(earnedInRange({ earned: 1_200 })).toBe(1_200);
    expect(earnedInRange({ earned: 1_200, overtime: null, salary: null })).toBe(1_200);
    expect(earnedInRange(undefined)).toBe(0);
  });

  it('adds a week up to what the month total says of it', () => {
    // A monthly wage of 30 000 on three days, and a night at half again.
    const week = [
      { earned: 1_200, overtime: 0, salary: 10_000 },
      { earned: 0, overtime: 0, salary: 10_000 },
      { earned: 800, overtime: 120, salary: 10_000 },
      null,
    ];

    expect(sumEarned(week)).toBe(32_120);
  });
});

describe('a saved day', () => {
  it('keeps the parts the month gave it, a save having no week around it', () => {
    const held = { earned: 1_000, overtime: 150, salary: 1_350 };
    const saved = { earned: 1_200, overtime: null, salary: null, note: 'later' };

    expect(withParts(saved, held)).toEqual({ earned: 1_200, overtime: 150, salary: 1_350, note: 'later' });
  });

  it("takes the server's parts where it sent them", () => {
    const fresh = { earned: 1_200, overtime: 0, salary: 900 };

    expect(withParts(fresh, { earned: 1_000, overtime: 150, salary: 1_350 })).toBe(fresh);
  });

  it('starts a day nobody had with no parts', () => {
    expect(withParts({ earned: 500, overtime: null, salary: null }, undefined)).toEqual({
      earned: 500,
      overtime: null,
      salary: null,
    });
  });
});
