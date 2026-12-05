/// <reference types="node" />
import { describe, expect, it } from 'vitest';

import { spanMinutes } from '@/lib/real-hours';
import { templateHoursOn } from '@/lib/types';

// Set before any date is made: Node reads it again on assignment.
process.env.TZ = 'Europe/Kyiv';

/** 25 October 2026: 04:00 goes back to 03:00. */
const AUTUMN = '2026-10-24';
/** 28 March 2027: 03:00 goes on to 04:00. */
const SPRING = '2027-03-27';
const ORDINARY = '2026-10-17';

// The same nights ClockChangeTests.cs pays and the web panel shows.
describe('a night the clocks change on, in Kyiv', () => {
  it('is really running in that zone', () => {
    expect(new Date(2026, 9, 25, 12).getTimezoneOffset()).toBe(-120);
    expect(new Date(2026, 9, 24, 12).getTimezoneOffset()).toBe(-180);
  });

  it.each([
    [AUTUMN, 9 * 60],
    [SPRING, 7 * 60],
    [ORDINARY, 8 * 60],
  ])('lasts the minutes that passed on %s', (date, minutes) => {
    expect(spanMinutes(date, '22:00', '06:00')).toBe(minutes);
  });

  it('reads an edge in the repeated hour as its second pass', () => {
    expect(spanMinutes(AUTUMN, '22:00', '03:30')).toBe(6.5 * 60);
    expect(spanMinutes('2026-10-25', '03:30', '08:00')).toBe(4.5 * 60);
  });

  it('reads an edge in the skipped hour past the jump, and never less than nothing', () => {
    expect(spanMinutes(SPRING, '22:00', '03:30')).toBe(5.5 * 60);
    expect(spanMinutes('2027-03-28', '03:30', '08:00')).toBe(3.5 * 60);
    expect(spanMinutes('2027-03-28', '03:30', '04:00')).toBe(0);
  });

  it('has no time between equal edges', () => {
    expect(spanMinutes(AUTUMN, '03:30', '03:30')).toBe(0);
  });

  it.each([
    [AUTUMN, 9],
    [SPRING, 7],
    [ORDINARY, 8],
  ])('puts a template on %s at the hours it is paid', (date, hours) => {
    const night = { start_time: '22:00', end_time: '06:00', break_minutes: 0 };

    expect(templateHoursOn(night, date)).toBe(hours);
    expect(templateHoursOn({ ...night, break_minutes: 30 }, date)).toBe(hours - 0.5);
  });

  it('keeps a template whose edges meet a day long', () => {
    expect(templateHoursOn({ start_time: '09:00', end_time: '09:00', break_minutes: 0 }, AUTUMN)).toBe(24);
  });
});
