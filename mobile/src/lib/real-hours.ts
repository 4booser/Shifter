import { instantAt } from '@/lib/shift-window-rule';

/**
 * Real minutes between two wall times on a date, in the phone's zone.
 *
 * A shift is paid for the time that really passed: on the night the clocks go
 * back 22:00–06:00 is nine hours, on the night they go forward seven, and on
 * every other night eight. The server measures it the same way, between the
 * two instants the wall readings name, so a preview here agrees with the day
 * it saves. The wall times stay what is shown.
 */

const DAY = 24 * 60;

const minutesOf = (time: string): number => Number(time.slice(0, 2)) * 60 + Number(time.slice(3, 5));

/** Real minutes from start to end on the date, an end before the start running into the next day; equal edges are none. */
export const spanMinutes = (date: string, start: string, end: string): number => {
  const from = minutesOf(start);
  let to = minutesOf(end);

  if (to === from) return 0;
  if (to < from) to += DAY;

  return Math.max(0, Math.round((instantAt(date, to) - instantAt(date, from)) / 60_000));
};
