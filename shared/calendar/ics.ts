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

/**
 * One formatter for each zone asked about, or null for a zone this device
 * does not know: an Outlook name such as «Pacific Standard Time», or one newer
 * than its time zone data. Made once, since making one is the slow part, and a
 * whole calendar asks about the same zone thousands of times.
 */
const formatters = new Map<string, Intl.DateTimeFormat | null>();

const formatterFor = (zone: string): Intl.DateTimeFormat | null => {
  if (formatters.has(zone)) return formatters.get(zone) ?? null;

  let made: Intl.DateTimeFormat | null;

  try {
    made = new Intl.DateTimeFormat('en-US', {
      timeZone: zone,
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      hourCycle: 'h23',
    });
  } catch {
    made = null;
  }

  formatters.set(zone, made);

  return made;
};

/** Whether a moment can be read on the clock of this zone here. UTC always can, without asking Intl. */
const knowsZone = (zone: string): boolean => zone === 'UTC' || formatterFor(zone) !== null;

/** The wall clock in a zone at a moment, or null where this device does not know the zone. */
const wallIn = (at: Date, zone: string): Stamp | null => {
  if (zone === 'UTC') {
    return {
      date: `${at.getUTCFullYear()}-${pad(at.getUTCMonth() + 1)}-${pad(at.getUTCDate())}`,
      time: `${pad(at.getUTCHours())}:${pad(at.getUTCMinutes())}`,
    };
  }

  const format = formatterFor(zone);

  if (format === null) return null;

  try {
    const parts = format.formatToParts(at);
    const part = (type: string) => parts.find((piece) => piece.type === type)?.value ?? '';
    const date = `${part('year')}-${part('month')}-${part('day')}`;
    // Midnight is «24» on some engines however the hour cycle is asked for.
    const time = `${part('hour').replace(/^24$/, '00')}:${part('minute')}`;

    return /^\d{4}-\d{2}-\d{2}$/.test(date) && /^\d{2}:\d{2}$/.test(time) ? { date, time } : null;
  } catch {
    return null;
  }
};

/** A moment on the device's own clock. */
const wallHere = (at: Date): Stamp => ({
  date: `${at.getFullYear()}-${pad(at.getMonth() + 1)}-${pad(at.getDate())}`,
  time: `${pad(at.getHours())}:${pad(at.getMinutes())}`,
});

/**
 * One date or date-time value into wall-clock date+time. A moment in UTC (the
 * trailing Z) is read on the clock of `zone`, the entry's own, where it has
 * one this device knows, and on the device's clock otherwise: the dates it is
 * matched against, a series' own, are that zone's.
 */
const parseStamp = (raw: string, zone: string | null = null): Stamp | null => {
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
    return (zone === null ? null : wallIn(at, zone)) ?? wallHere(at);
  }

  return {
    date: `${full[1]}-${full[2]}-${full[3]}`,
    time: `${full[4]}:${full[5]}`,
  };
};

/** The TZID a property line names, without the quotes some writers put round it. */
const zoneOf = (head: string): string | null => {
  const param = head.split(';').slice(1).find((piece) => piece.trim().toUpperCase().startsWith('TZID='));

  if (param === undefined) return null;

  const zone = param.slice(param.indexOf('=') + 1).trim().replace(/^"(.*)"$/, '$1');

  return zone === '' ? null : zone;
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

/** A date and an "HH:mm" on UTC's clock as milliseconds since the epoch. */
const momentOf = (date: string, time: string): number =>
  dayNumber(date) * 86_400_000 + (Number(time.slice(0, 2)) * 60 + Number(time.slice(3, 5))) * 60_000;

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
  start: Stamp,
  zone: string | null,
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

  if (freq !== 'WEEKLY' && freq !== 'DAILY' && freq !== 'MONTHLY' && freq !== 'YEARLY') return null;
  if (NARROWING.some((part) => parts.has(part))) return null;

  // A monthly or yearly rule is followed only plain, on the first date's own
  // day of the month or of the year: a birthday, a holiday, the day rent is
  // due. BYDAY there is «the second Sunday», which is another matter.
  const plain = freq === 'MONTHLY' || freq === 'YEARLY';

  if (plain && parts.has('BYDAY')) return null;

  const interval = Number(parts.get('INTERVAL') ?? '1');

  if (!Number.isInteger(interval) || interval < 1 || interval > 4) return null;

  const count = parts.has('COUNT') ? Number(parts.get('COUNT')) : null;

  if (count !== null && (!Number.isInteger(count) || count < 1)) return null;

  const untilRaw = parts.get('UNTIL');
  const untilStamp = untilRaw !== undefined ? parseStamp(untilRaw, zone) : null;

  if (untilRaw !== undefined && untilStamp === null) return null;

  const until = untilStamp === null ? null : dayNumber(untilStamp.date);
  // UNTIL is a moment, and the last date is the one whose start is not past
  // it. Google ends a series at 23:59:59 of the day before in the entry's own
  // zone, written in UTC: read on another clock, or as a date alone, it ran
  // the series a date too far or stopped it a date short.
  // Where the series' zone is one this device does not know, a moment in UTC
  // could only be read on the device's clock, and the hours of two different
  // clocks say nothing about each other: the date alone decides there.
  const untilOnOwnClock = !/Z$/i.test(untilRaw ?? '') || zone === null || knowsZone(zone);
  const pastUntil = (day: number) =>
    until !== null
    && untilStamp !== null
    && untilOnOwnClock
    && day === until
    && untilStamp.time !== null
    && (start.time ?? '00:00') > untilStamp.time;

  const first = dayNumber(start.date);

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
  // What a day is stepped over by: whole periods of a daily or weekly rule,
  // whose place in the period says whether it is on; any number of days of a
  // monthly or yearly one, whose dates say it themselves.
  const period = freq === 'DAILY' ? interval : freq === 'WEEKLY' ? 7 * interval : 1;
  const [startYear, startMonth, startDay] = start.date.split('-').map(Number);

  /**
   * Whether a day is one of a plain monthly or yearly rule. A month without
   * the day, the 31st in April or the 29th of February in most years, has no
   * date of the rule, as RFC 5545 has it, rather than the last day instead.
   */
  const onPlain = (day: number): boolean => {
    const [year, month, date] = dateOf(day).split('-').map(Number);

    if (date !== startDay) return false;

    return freq === 'MONTHLY'
      ? ((year - startYear) * 12 + (month - startMonth)) % interval === 0
      : month === startMonth && (year - startYear) % interval === 0;
  };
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

    if (pastUntil(day)) break;

    const inSet = weekdays === null || weekdays.includes(weekdayOf(day));
    const onInterval = plain
      ? onPlain(day)
      : freq === 'DAILY'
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
  /**
   * The zone the series is laid out in, which UNTIL, EXDATE and RECURRENCE-ID
   * written in UTC are read in: the one DTSTART names, UTC where DTSTART is
   * itself in UTC, and the device's own (null) where it is floating.
   */
  zone: string | null;
  /** DTSTART on the clock of that zone, which the rule's weekdays are counted on. */
  ruleStart: Stamp | null;
  /** DTSTART is a moment in UTC, and so is every date of the series until it is moved to the device's clock. */
  utc: boolean;
  /** DTEND read on UTC's clock, for how long each date of a series in UTC lasts. */
  ruleEnd: Stamp | null;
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
  /**
   * EXDATE and RECURRENCE-ID as written, read once the event is closed: a
   * value in UTC is read in the zone DTSTART names, and Apple writes DTSTART
   * after them.
   */
  let exdates: string[] = [];
  let recurrence: string | null = null;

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
          zone: null,
          ruleStart: null,
          utc: false,
          ruleEnd: null,
          end: null,
          rrule: null,
          exdates: new Set(),
          recurrenceId: null,
          cancelled: false,
        };
        nested = 0;
        exdates = [];
        recurrence = null;
      } else if (current !== null) {
        nested += 1;
      }

      continue;
    }

    if (name === 'END') {
      if (current === null) continue;

      if (nested > 0) nested -= 1;
      else if (block === 'VEVENT') {
        const zone = current.zone;

        for (const raw of exdates) {
          const date = parseStamp(raw, zone)?.date;

          if (date !== undefined) current.exdates.add(date);
        }

        current.recurrenceId = recurrence === null ? null : parseStamp(recurrence, zone)?.date ?? null;
        entries.push(current);
        current = null;
      }

      continue;
    }

    if (current === null || nested > 0) continue;

    if (name === 'UID') current.uid = value.trim();
    else if (name === 'SUMMARY') current.summary = unescapeText(value).trim();
    else if (name === 'DTSTART') {
      current.start = parseStamp(value);
      current.utc = /Z\s*$/i.test(value);
      current.ruleStart = current.utc ? parseStamp(value, 'UTC') : current.start;
      current.zone = zoneOf(head) ?? (current.utc ? 'UTC' : null);
    } else if (name === 'DTEND') {
      current.end = parseStamp(value);
      current.ruleEnd = /Z\s*$/i.test(value) ? parseStamp(value, 'UTC') : null;
    }
    else if (name === 'RRULE') current.rrule = value.trim();
    else if (name === 'RECURRENCE-ID') recurrence = value;
    else if (name === 'STATUS') current.cancelled = block === 'CANCELLED';
    else if (name === 'EXDATE') exdates.push(...value.split(','));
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
  /** The UIDs whose series is in the file, as against a moved date sent alone. */
  const series = new Set(entries.filter((entry) => entry.rrule !== null && entry.recurrenceId === null).map((entry) => entry.uid));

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

    let laidOut: { date: string; start: string | null; end: string | null }[];

    if (entry.rrule === null || entry.recurrenceId !== null) {
      // The same window as a series': a single entry from three years ago is
      // as much a history as the series' dates from then. A moved date of a
      // series goes with the series, which says itself whether it began
      // earlier or goes on later: Google keeps every date ever moved, years of
      // them each way, and counted one by one they filled the count of older
      // entries, while a lone date next November came in with nothing round it.
      const moved = entry.recurrenceId !== null;

      if (dayNumber(start.date) < from) {
        if (!moved) older += 1;

        continue;
      }

      // One sent alone, an invitation to a single date of somebody else's
      // series, is a single entry like any other.
      if (moved && series.has(entry.uid) && dayNumber(start.date) > to) continue;

      laidOut = [{ date: start.date, start: start.time, end: end?.time ?? null }];
    } else {
      const excluded = new Set([...entry.exdates, ...(entry.uid === null ? [] : replaced.get(entry.uid) ?? [])]);
      // A series in UTC is followed on UTC's days a day wider each way, and
      // its dates are kept by the window once they are on the device's clock.
      const wide = entry.utc ? { from: from - 1, to: to + 1 } : window;
      const laid = expand(entry.ruleStart ?? start, entry.zone, entry.rrule, wide, excluded);

      if (laid === null) {
        unparsed.push(summary);

        continue;
      }

      if (laid.clipped) clipped.push(summary);
      if (laid.older) older += 1;

      // A series written in UTC repeats on UTC's weekdays: a shift from midnight
      // in Kyiv is 22:00 of the day before there. Each date is moved over to
      // the device's clock after the rule has been followed, hours and all,
      // since a change of the clocks there moves the hours of the later ones.
      const first = entry.ruleStart;
      const ruleTime = first?.time ?? null;
      const ruleEnd = entry.ruleEnd;

      if (entry.utc && first !== null && ruleTime !== null) {
        const length = ruleEnd?.time != null ? momentOf(ruleEnd.date, ruleEnd.time) - momentOf(first.date, ruleTime) : null;

        laidOut = laid.dates
          .map((date) => {
            const at = momentOf(date, ruleTime);
            const here = wallHere(new Date(at));

            return {
              date: here.date,
              start: here.time,
              end: length === null ? end?.time ?? null : wallHere(new Date(at + length)).time,
            };
          })
          .filter((item) => dayNumber(item.date) >= from && dayNumber(item.date) <= to);
      } else {
        laidOut = laid.dates.map((date) => ({ date, start: start.time, end: end?.time ?? null }));
      }
    }

    for (const item of laidOut) occurrences.push({ summary, ...item });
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
