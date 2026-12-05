/* A deliberately small ICS reader. */

export interface IcsOccurrence {
  summary: string;
  /** yyyy-MM-dd, wall-clock date. */
  date: string;
  /** HH:mm, or null for an all-day event. */
  start: string | null;
  end: string | null;
}

export interface IcsRead {
  occurrences: IcsOccurrence[];
  /** Summaries whose recurrence we refused to guess. */
  unparsed: string[];
  /**
   * Summaries of repeating entries that go on past the end of the window,
   * with dates there that are not among the occurrences. Said, so that nobody
   * takes the dates shown for all of them: the file brought in again later
   * lays out the next ones.
   */
  clipped: string[];
  /**
   * How many entries had dates before the window that were left out: single
   * ones dated before it, and series that began before it. A file exported
   * whole carries years of them, and they are a history, not a rota.
   */
  older: number;
  /** The stretch repeating entries were laid out over, both ends included. */
  window: { from: string; to: string };
}

export interface IcsOptions {
  /** yyyy-MM-dd, the reader's own today. The device's date when not given. */
  today?: string;
  /** How far ahead of today a repeating entry is laid out. */
  aheadDays?: number;
  /** How far behind today a repeating entry is laid out. */
  backDays?: number;
}

/**
 * How far a repeating entry is laid out by default. Ahead: about four months,
 * enough to plan by and short of a year nobody's rota reaches. Behind: one
 * month, which is the past a person may still want written down as worked.
 * Anything older is a history, not a rota, and the file is not a payroll.
 */
export const AHEAD_DAYS = 120;
export const BACK_DAYS = 31;

/**
 * The most days a repeating entry is walked through before it is given up on.
 * Only a rule counted from its very first date (COUNT) is walked from the
 * start; this is several centuries of days, and a rule past it is reported
 * as unread rather than cut short without a word.
 */
const MOST_STEPS = 200_000;

/** RFC 5545 line folding: CRLF followed by a space continues the line. */
const unfold = (text: string): string[] =>
  text
    .replace(/\r\n[ \t]/g, '')
    .replace(/\n[ \t]/g, '')
    .split(/\r?\n/)
    .map((line) => line.replace(/\r$/, ''))
    .filter((line) => line.length > 0);

/**
 * A TEXT value as it was written before RFC 5545 escaped it: «Смена\, бар» is
 * «Смена, бар». A line break inside a name is read as a space, since a name is
 * one line wherever it is shown.
 */
const unescapeText = (value: string): string =>
  value.replace(/\\([\\;,nN])/g, (_, char: string) => (char === 'n' || char === 'N' ? ' ' : char));

interface Stamp {
  date: string;
  time: string | null;
}

const pad = (value: number) => String(value).padStart(2, '0');

/** One DTSTART/DTEND value into wall-clock date+time. */
const parseStamp = (raw: string): Stamp | null => {
  const value = raw.trim();
  const dateOnly = /^(\d{4})(\d{2})(\d{2})$/.exec(value);

  if (dateOnly !== null) {
    return { date: `${dateOnly[1]}-${dateOnly[2]}-${dateOnly[3]}`, time: null };
  }

  const full = /^(\d{4})(\d{2})(\d{2})T(\d{2})(\d{2})(\d{2})?(Z)?$/.exec(value);

  if (full === null) return null;

  if (full[7] === 'Z') {
    const at = new Date(Date.UTC(
      Number(full[1]), Number(full[2]) - 1, Number(full[3]),
      Number(full[4]), Number(full[5]), Number(full[6] ?? '0'),
    ));

    return {
      date: `${at.getFullYear()}-${pad(at.getMonth() + 1)}-${pad(at.getDate())}`,
      time: `${pad(at.getHours())}:${pad(at.getMinutes())}`,
    };
  }

  return {
    date: `${full[1]}-${full[2]}-${full[3]}`,
    time: `${full[4]}:${full[5]}`,
  };
};

const BYDAY: Record<string, number> = { SU: 0, MO: 1, TU: 2, WE: 3, TH: 4, FR: 5, SA: 6 };

/**
 * Parts of a rule that narrow it in ways this reader does not follow. A rule
 * that carries one is reported rather than laid out as if it did not: «every
 * week, in June only» read as «every week» is a summer of wrong shifts.
 */
const NARROWING = ['BYMONTH', 'BYMONTHDAY', 'BYYEARDAY', 'BYWEEKNO', 'BYSETPOS', 'BYHOUR', 'BYMINUTE', 'BYSECOND'];

/** Days since 1970-01-01 for a yyyy-MM-dd: day arithmetic without a time zone to trip on. */
const dayNumber = (date: string): number =>
  Date.UTC(Number(date.slice(0, 4)), Number(date.slice(5, 7)) - 1, Number(date.slice(8, 10))) / 86_400_000;

const dateOf = (day: number): string => new Date(day * 86_400_000).toISOString().slice(0, 10);

/** 0 for Sunday, as Date.getDay counts. The first of January 1970 was a Thursday. */
const weekdayOf = (day: number): number => (((day + 4) % 7) + 7) % 7;

const localToday = (): string => {
  const now = new Date();

  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
};

interface Laid {
  dates: string[];
  /** Whether the series goes on past the end of the window. */
  clipped: boolean;
  /** Whether it had dates before the window, left out. */
  older: boolean;
}

/**
 * Lays one repeating entry out over the window. Null means the rule was
 * beyond us.
 *
 * A rule is followed from its first date, as RFC 5545 counts it, and only the
 * dates inside the window are kept: an endless weekly shift entered two years
 * ago is this month's and the next three's, not the first four months after
 * it was entered. Dates taken out of the series (EXDATE) and dates moved
 * elsewhere (an entry with RECURRENCE-ID) still count towards COUNT, and are
 * not laid out.
 */
const expand = (
  start: string,
  rrule: string,
  window: { from: number; to: number },
  excluded: Set<string>,
): Laid | null => {
  const parts = new Map(
    rrule.split(';').map((piece) => {
      const [key, value] = piece.split('=');

      return [key.trim().toUpperCase(), (value ?? '').trim().toUpperCase()] as const;
    }),
  );

  const freq = parts.get('FREQ');

  if (freq !== 'WEEKLY' && freq !== 'DAILY') return null;
  if (NARROWING.some((part) => parts.has(part))) return null;

  const interval = Number(parts.get('INTERVAL') ?? '1');

  if (!Number.isInteger(interval) || interval < 1 || interval > 4) return null;

  const count = parts.has('COUNT') ? Number(parts.get('COUNT')) : null;

  if (count !== null && (!Number.isInteger(count) || count < 1)) return null;

  const untilRaw = parts.get('UNTIL');
  const untilStamp = untilRaw !== undefined ? parseStamp(untilRaw) : null;

  if (untilRaw !== undefined && untilStamp === null) return null;

  const until = untilStamp === null ? null : dayNumber(untilStamp.date);

  const first = dayNumber(start);

  // WEEKLY without BYDAY recurs on the start's own weekday — not daily.
  let weekdays: number[] | null = null;

  if (parts.has('BYDAY')) {
    const named = parts.get('BYDAY')!.split(',').map((day) => BYDAY[day.trim()]);

    // «1MO», the first Monday of a month, has no place in a weekly rule, and
    // a day that does not read is not quietly dropped from the set.
    if (named.length === 0 || named.some((day) => day === undefined)) return null;

    weekdays = named;
  } else if (freq === 'WEEKLY') {
    weekdays = [weekdayOf(first)];
  }

  // Weeks of a WEEKLY rule are counted from the week start (WKST, Monday
  // unless said otherwise) of the week holding the first date, not from the
  // first date itself: «every other week, Mondays and Wednesdays» from a
  // Wednesday has its next Monday twelve days later, not five.
  const weekStart = BYDAY[parts.get('WKST') ?? 'MO'];

  if (weekStart === undefined) return null;

  const firstWeek = first - ((weekdayOf(first) - weekStart + 7) % 7);
  const period = freq === 'DAILY' ? interval : 7 * interval;
  const stop = Math.min(until ?? Infinity, window.to);

  let step = 0;
  let produced = 0;
  let clipped = false;
  let older = false;

  // Without a count, every period before the window can be stepped over
  // whole: what is in them is not kept, and nothing in them is counted.
  if (count === null && window.from > first) {
    step = Math.floor((window.from - first) / period) * period;
    older = step > 0;
  }

  const dates: string[] = [];

  while (first + step <= stop) {
    if (step > MOST_STEPS) return null;

    const day = first + step;
    const inSet = weekdays === null || weekdays.includes(weekdayOf(day));
    const onInterval = freq === 'DAILY'
      ? step % interval === 0
      : Math.floor((day - firstWeek) / 7) % interval === 0;

    if (inSet && onInterval) {
      produced += 1;

      if (day < window.from) older = true;
      else if (!excluded.has(dateOf(day))) dates.push(dateOf(day));

      if (count !== null && produced >= count) return { dates, clipped, older };
    }

    step += 1;
  }

  // Stopped by the window rather than by the rule's own end: there is more.
  if (first + step > window.to && (until === null || until > window.to)) clipped = true;

  return { dates, clipped, older };
};

interface Entry {
  uid: string | null;
  summary: string;
  start: Stamp | null;
  end: Stamp | null;
  rrule: string | null;
  /** Dates taken out of the series. */
  exdates: Set<string>;
  /** The date of the series this entry stands in for, where it is a moved or changed one. */
  recurrenceId: string | null;
  cancelled: boolean;
}

/** Every VEVENT of the file, its own lines only: an alarm inside one has a SUMMARY of its own. */
const entriesOf = (text: string): Entry[] => {
  const entries: Entry[] = [];
  let current: Entry | null = null;
  /** Components opened inside the event and not yet closed, such as a VALARM. */
  let nested = 0;

  for (const line of unfold(text)) {
    const colon = line.indexOf(':');

    if (colon < 0) continue;

    const head = line.slice(0, colon);
    const value = line.slice(colon + 1);
    const name = head.split(';')[0].trim().toUpperCase();
    const block = value.trim().toUpperCase();

    if (name === 'BEGIN') {
      if (block === 'VEVENT' && current === null) {
        current = {
          uid: null,
          summary: '',
          start: null,
          end: null,
          rrule: null,
          exdates: new Set(),
          recurrenceId: null,
          cancelled: false,
        };
        nested = 0;
      } else if (current !== null) {
        nested += 1;
      }

      continue;
    }

    if (name === 'END') {
      if (current === null) continue;

      if (nested > 0) nested -= 1;
      else if (block === 'VEVENT') {
        entries.push(current);
        current = null;
      }

      continue;
    }

    if (current === null || nested > 0) continue;

    if (name === 'UID') current.uid = value.trim();
    else if (name === 'SUMMARY') current.summary = unescapeText(value).trim();
    else if (name === 'DTSTART') current.start = parseStamp(value);
    else if (name === 'DTEND') current.end = parseStamp(value);
    else if (name === 'RRULE') current.rrule = value.trim();
    else if (name === 'RECURRENCE-ID') current.recurrenceId = parseStamp(value)?.date ?? null;
    else if (name === 'STATUS') current.cancelled = block === 'CANCELLED';
    else if (name === 'EXDATE') {
      for (const piece of value.split(',')) {
        const date = parseStamp(piece)?.date;

        if (date !== undefined) current.exdates.add(date);
      }
    }
  }

  return entries;
};

export const readIcs = (text: string, options: IcsOptions = {}): IcsRead => {
  const today = options.today ?? localToday();
  const from = dayNumber(today) - (options.backDays ?? BACK_DAYS);
  const to = dayNumber(today) + (options.aheadDays ?? AHEAD_DAYS);
  const window = { from, to };

  const entries = entriesOf(text);

  // A moved or changed date of a series is an entry of its own, with the
  // series' UID and the date it replaces. The series leaves that date alone,
  // and the entry is laid out where it now is, or nowhere if it was called off.
  const replaced = new Map<string, Set<string>>();

  for (const entry of entries) {
    if (entry.uid === null || entry.recurrenceId === null) continue;

    const dates = replaced.get(entry.uid) ?? new Set<string>();

    dates.add(entry.recurrenceId);
    replaced.set(entry.uid, dates);
  }

  const occurrences: IcsOccurrence[] = [];
  const unparsed: string[] = [];
  const clipped: string[] = [];
  let older = 0;

  for (const entry of entries) {
    const { summary, start, end } = entry;

    if (summary === '' || start === null || entry.cancelled) continue;

    let dates: string[];

    if (entry.rrule === null || entry.recurrenceId !== null) {
      // The same window as a series': a single entry from three years ago is
      // as much a history as the series' dates from then.
      if (dayNumber(start.date) < from) {
        older += 1;

        continue;
      }

      dates = [start.date];
    } else {
      const excluded = new Set([...entry.exdates, ...(entry.uid === null ? [] : replaced.get(entry.uid) ?? [])]);
      const laid = expand(start.date, entry.rrule, window, excluded);

      if (laid === null) {
        unparsed.push(summary);

        continue;
      }

      if (laid.clipped) clipped.push(summary);
      if (laid.older) older += 1;

      dates = laid.dates;
    }

    for (const date of dates) {
      occurrences.push({ summary, date, start: start.time, end: end?.time ?? null });
    }
  }

  occurrences.sort((a, b) => (a.date < b.date ? -1 : a.date > b.date ? 1 : 0));

  return {
    occurrences,
    unparsed: [...new Set(unparsed)],
    clipped: [...new Set(clipped)],
    older,
    window: { from: dateOf(from), to: dateOf(to) },
  };
};

/**
 * The occurrences split at today: what has not happened yet, and what has.
 * The past is brought in only when a person says so, since on the calendar a
 * shift on a day gone by counts as worked, and its money with it.
 */
export const splitAtToday = (
  occurrences: IcsOccurrence[],
  today: string = localToday(),
): { coming: IcsOccurrence[]; past: IcsOccurrence[] } => ({
  coming: occurrences.filter((item) => item.date >= today),
  past: occurrences.filter((item) => item.date < today),
});
