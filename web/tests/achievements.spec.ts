import { AchievementStats, achievementStats, unlockedIds } from '@/lib/calendar/achievements';

const none: AchievementStats = {
  shifts: 0,
  earned: 0,
  tips: 0,
  salesUnits: 0,
  longestStreak: 0,
  longestDay: 0,
  heaviestMonth: 0,
  nightShifts: 0,
  earlyShifts: 0,
  weekdaysCovered: 0,
  fullestWeek: 0,
};

// The figures themselves are counted by the server (BadgeFiguresTests); here
// only what the browser does with them.
describe('achievementStats', () => {
  it('reads every figure the server counts under the name the badges use', () => {
    expect(
      achievementStats({
        shifts: 1,
        earned: 2,
        tips: 3,
        sales_units: 4,
        longest_streak: 5,
        longest_day: 6,
        heaviest_month: 7,
        night_shifts: 8,
        early_shifts: 9,
        weekdays_covered: 10,
        fullest_week: 11,
      }),
    ).toEqual({
      shifts: 1,
      earned: 2,
      tips: 3,
      salesUnits: 4,
      longestStreak: 5,
      longestDay: 6,
      heaviestMonth: 7,
      nightShifts: 8,
      earlyShifts: 9,
      weekdaysCovered: 10,
      fullestWeek: 11,
    });
  });
});

describe('unlockedIds', () => {
  it('unlocks the first shift from a single worked shift', () => {
    const stats = { ...none, shifts: 1, longestStreak: 1, longestDay: 8 };

    expect(unlockedIds(stats)).toContain('first-shift');
    expect(unlockedIds(stats)).not.toContain('ten-shifts');
  });

  it('unlocks the marathon on a 12-hour day', () => {
    expect(unlockedIds({ ...none, shifts: 1, longestDay: 12 })).toContain('marathon');
  });
});
