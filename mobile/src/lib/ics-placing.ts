import type * as Wire from '@/lib/api-schema';

import { CalendarDayData, DaysResponse } from './types';

/** What a calendar file, or a rota read off a photo, comes to once somebody has said which of its entries are shifts. With nothing native in it. */

/** What became of a run of placements, each of them counted once. */
export interface Placed {
  /** Was not there, and is now. */
  added: number;
  /** Left as it stood: it was there already. */
  already: number;
  /** Not written: the calendar could not be read, or the server said no. */
  failed: number;
}

export interface IcsShift {
  date: string;
  templateId: number;
}

/** An entry that is not work: one day, a name, and hours or none. */
export interface IcsEvent {
  name: string;
  date: string;
  /** "HH:mm", or null where it takes the whole day. */
  start: string | null;
  end: string | null;
}

/** The app's one door to the backend, handed in so that these rules run without a phone under them. */
type Call = <T>(path: string, options?: { method?: string; body?: unknown }) => Promise<T>;

/** The most dates the server takes in one stroke. */
const STROKE_DATES = 400;

/** What a stroke says of each day it reached. An older server does not say whether it changed anything. */
type Struck = CalendarDayData & Partial<Pick<Wire.StruckDayDto, 'changed'>>;

export interface Placing {
  shifts: Placed;
  events: Placed;
  /**
   * Set where the calendar could not be read, and so nothing was written:
   * there is no network, or the server did not answer. The screens say so
   * in those words, because «failed» alone reads like the file's fault.
   */
  unread?: true;
}

/**
 * Puts shifts and events on the calendar where they are not yet: the write
 * path of the calendar file and of the rota read off a photo.
 *
 * The same entries again change nothing. A shift goes on by the server's own
 * stroke, the one the brush paints with: it adds to the day as the server has
 * it and has no way to take anything off, so tips, sales and a note written
 * there stay, whatever this phone has seen of the day. The stroke is also
 * where a shift on a day already gone by is counted as worked, by the same
 * rule the site's import and the brush follow. An event is known by its day,
 * its name and its hours, so it is not made a second time: a rota that changed
 * is brought in again, and that used to leave every dentist and every birthday
 * on the calendar twice.
 *
 * Every entry ends in one of the three counts, and one that fails does not
 * take the rest with it. What is said afterwards is then what happened.
 *
 * What stands is asked once, for the whole stretch. Nothing goes out when that
 * cannot be asked: the write needs the network, and is not queued for later,
 * since a placement decided on a calendar nobody could read is a guess.
 */
export async function placeIcs(call: Call, shifts: IcsShift[], events: IcsEvent[]): Promise<Placing> {
  const placed: Placing = {
    shifts: { added: 0, already: 0, failed: 0 },
    events: { added: 0, already: 0, failed: 0 },
  };

  const dates = [...shifts, ...events].map((item) => item.date).sort();

  if (dates.length === 0) return placed;

  let standing: DaysResponse;

  try {
    standing = await call<DaysResponse>(`/shifter/v1/days?from=${dates[0]}&to=${dates[dates.length - 1]}`);
  } catch {
    // Without knowing what is there nothing goes out: an event would be made
    // a second time, and the counts would say nothing true.
    placed.shifts.failed = shifts.length;
    placed.events.failed = events.length;
    placed.unread = true;

    return placed;
  }

  const read = new Map(standing.days.map((day) => [day.date, day]));
  /** Per template, the dates that lack it, with how many times each was named. */
  const missing = new Map<number, Map<string, number>>();

  for (const { date, templateId } of shifts) {
    if (read.get(date)?.shifts.some((entry) => entry.shift_id === templateId) === true) {
      placed.shifts.already += 1;

      continue;
    }

    const wanted = missing.get(templateId) ?? new Map<string, number>();

    wanted.set(date, (wanted.get(date) ?? 0) + 1);
    missing.set(templateId, wanted);
  }

  for (const [templateId, wanted] of missing) {
    const lacking = [...wanted.keys()].sort();

    for (let at = 0; at < lacking.length; at += STROKE_DATES) {
      const run = lacking.slice(at, at + STROKE_DATES);
      const named = run.reduce((sum, date) => sum + (wanted.get(date) ?? 0), 0);

      try {
        const struck = await call<Struck[]>('/shifter/v1/days/bulk', {
          method: 'POST',
          body: { dates: run, shift_id: templateId, mode: 'add' },
        });
        // Put there by another device since the read is not this run's to
        // count as added.
        const added = struck.filter((day) => day.changed !== false).length;

        placed.shifts.added += added;
        // A day takes a template once, however many times the entries name it.
        placed.shifts.already += named - added;
      } catch {
        placed.shifts.failed += named;
      }
    }
  }

  // One that runs over several days under the same name is somebody's leave,
  // not this evening.
  const mark = (name: string, date: string, start: string | null, end: string | null) =>
    JSON.stringify([date, name.trim(), start ?? null, end ?? null]);
  const known = new Set(
    (standing.events ?? [])
      .filter((event) => event.start_date === event.end_date)
      .map((event) => mark(event.name, event.start_date, event.start_time, event.end_time)),
  );

  for (const item of events) {
    const key = mark(item.name, item.date, item.start, item.end);

    if (known.has(key)) {
      placed.events.already += 1;

      continue;
    }

    try {
      await call('/shifter/v1/events', {
        method: 'POST',
        body: {
          name: item.name,
          symbol: null,
          colour: '#64748b',
          start_date: item.date,
          end_date: item.date,
          start_time: item.start,
          end_time: item.end,
          note: null,
          kind: 'ordinary',
          cost: 0,
        },
      });
      known.add(key);
      placed.events.added += 1;
    } catch {
      placed.events.failed += 1;
    }
  }

  return placed;
}
