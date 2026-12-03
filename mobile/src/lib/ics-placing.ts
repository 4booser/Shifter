import { CalendarDayData, DaysResponse, toSavePayload } from './types';

/** What a calendar file comes to once somebody has said which of its entries are shifts. With nothing native in it. */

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

/**
 * Puts a calendar file's entries on the calendar where they are not yet.
 *
 * The same file again changes nothing. A shift the day already has is left as
 * it stands, and an event is known by its day, its name and its hours, so it
 * is not made a second time: a rota that changed is brought in again, and that
 * used to leave every dentist and every birthday on the calendar twice.
 *
 * Every entry ends in one of the three counts, and one that fails does not
 * take the rest with it. What is said afterwards is then what happened.
 *
 * What stands is asked once, for the whole stretch the file covers. Asked per
 * shift, a long rota spent its requests on reading, and brought in a second
 * time it ran into the server's limit before it had found everything in place:
 * shifts that were there came back as failed.
 */
export async function placeIcs(
  call: Call,
  shifts: IcsShift[],
  events: IcsEvent[],
): Promise<{ shifts: Placed; events: Placed }> {
  const placed = {
    shifts: { added: 0, already: 0, failed: 0 },
    events: { added: 0, already: 0, failed: 0 },
  };

  const dates = [...shifts, ...events].map((item) => item.date).sort();

  if (dates.length === 0) return placed;

  let standing: DaysResponse;

  try {
    standing = await call<DaysResponse>(`/shifter/v1/days?from=${dates[0]}&to=${dates[dates.length - 1]}`);
  } catch {
    // Without knowing what is there nothing goes out: a shift would land on a
    // day built blind, and an event would be made a second time.
    placed.shifts.failed = shifts.length;
    placed.events.failed = events.length;

    return placed;
  }

  const read = new Map(standing.days.map((day) => [day.date, day]));

  for (const item of shifts) {
    // The day is always sent whole: what stands, with the placement appended,
    // on the version it was read at. A day edited since then refuses the
    // write, where a day built from memory would have overwritten the edit.
    const payload = toSavePayload(read.get(item.date));

    if (payload.shifts.some((entry) => entry.shift_id === item.templateId)) {
      placed.shifts.already += 1;

      continue;
    }

    payload.shifts.push({
      shift_id: item.templateId,
      worked: false,
      needs_cover: false,
      actual_start: null,
      actual_end: null,
      break_minutes: null,
      revenue: null,
    });

    try {
      const saved = await call<CalendarDayData>(`/shifter/v1/days/${item.date}`, { method: 'PUT', body: payload });

      // The day as it stands now, for another shift of the file on the same date to build on.
      read.set(item.date, saved);
      placed.shifts.added += 1;
    } catch {
      placed.shifts.failed += 1;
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
