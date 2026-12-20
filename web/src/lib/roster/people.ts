import type {
  PersonHoursMode,
  RosterHours,
  RosterPattern,
  RosterPerson,
  RosterPersonSave,
  RosterPosition,
  RosterShift,
} from '@/lib/api/roster';
import { WEEKDAY_LABELS, fromKey, shiftDays } from '@/lib/calendar/calendar-date';
import { WeekRow, flatOf, hasEmptyRow, rowsOf } from '@/lib/calendar/shift-hours';
import { CYCLE_MAX, positionIdsOf, shiftPosition } from '@/lib/roster/rules';
import { validHours } from './hours';

/** The colours a roster is drawn in. Lower case, which is how the server holds them. */
export const ROSTER_COLOURS = [
  '#6366f1',
  '#d97706',
  '#0891b2',
  '#db2777',
  '#65a30d',
  '#a855f7',
  '#059669',
  '#dc2626',
  '#2563eb',
  '#78716c',
] as const;

/** A person who takes their position's time, or the venue's. */
export const INHERIT: RosterHours<'inherit'> = { mode: 'inherit', start_time: null, end_time: null, week_hours: [] };

/** Nobody said which days they work: they are put on by hand. */
export const NO_PATTERN: RosterPattern = { kind: 'none', weekdays: [], on: null, off: null, from: null };

/** The next person's colour: one nobody wears yet, then round again. */
export function nextColour(people: RosterPerson[]): string {
  const worn = new Set(people.map((person) => person.colour));

  return ROSTER_COLOURS.find((colour) => !worn.has(colour)) ?? ROSTER_COLOURS[people.length % ROSTER_COLOURS.length];
}

/** The names behind these ids, for a sentence. Whoever the page never knew is left out rather than shown as a number. */
export function namesOf(ids: number[], people: RosterPerson[]): string {
  const known = new Map(people.map((person) => [person.id, person.name]));

  return ids.flatMap((id) => known.get(id) ?? []).join(', ');
}

/** Hours as a form holds them: the times as typed and the overrides as rows, either of which can be half made. */
export interface HoursDraft<Mode extends string = string> {
  mode: Mode;
  start: string;
  end: string;
  rows: WeekRow[];
}

/** Stored hours, ready to edit. */
export const draftOf = <Mode extends string>(hours: RosterHours<Mode>): HoursDraft<Mode> => ({
  mode: hours.mode,
  start: hours.start_time ?? '',
  end: hours.end_time ?? '',
  rows: rowsOf(hours.week_hours),
});

/** Whether every override row has its days and two different times. A row with no days would vanish on save and leave those days on the main time. */
export const rowsReady = (rows: WeekRow[]): boolean =>
  !hasEmptyRow(rows) && rows.every((row) => validHours(row.start, row.end));

/** A draft as the server keeps it, or null while own hours are half typed. Any other mode carries no times. */
export function hoursOf<Mode extends string>(draft: HoursDraft<Mode>): RosterHours<Mode> | null {
  if (draft.mode !== 'own') return { mode: draft.mode, start_time: null, end_time: null, week_hours: [] };

  if (!validHours(draft.start, draft.end) || !rowsReady(draft.rows)) return null;

  return { mode: draft.mode, start_time: draft.start, end_time: draft.end, week_hours: flatOf(draft.rows) };
}

const inCycle = (days: number | null): days is number => days !== null && Number.isInteger(days) && days >= 1 && days <= CYCLE_MAX;

/** A pattern as the server keeps it, the fields of the other kinds let go, or null while it is not one yet. */
export function patternOf(pattern: RosterPattern): RosterPattern | null {
  if (pattern.kind === 'weekdays') {
    if (pattern.weekdays.length === 0) return null;

    return { ...NO_PATTERN, kind: 'weekdays', weekdays: [...new Set(pattern.weekdays)].sort((one, two) => one - two) };
  }

  if (pattern.kind === 'cycle') {
    if (!inCycle(pattern.on) || !inCycle(pattern.off) || pattern.from === null) return null;

    return { ...NO_PATTERN, kind: 'cycle', on: pattern.on, off: pattern.off, from: pattern.from };
  }

  return NO_PATTERN;
}

/** Everything the person form holds. */
export interface PersonFields {
  name: string;
  colour: string;
  /** Their positions in the order they were picked, the main one first. Empty is none. */
  positionIds: number[];
  hours: HoursDraft<PersonHoursMode>;
  pattern: RosterPattern;
}

/** A form's values the way the server will keep them, so the screen is not corrected by the answer; null while a section is half done, which holds the save back. Built field by field, so no position name can ride along; position_id goes too, as the main one, for a server from before more positions. */
export function cleanPerson(fields: PersonFields): RosterPersonSave | null {
  const name = fields.name.trim();
  const hours = hoursOf(fields.hours);
  const pattern = patternOf(fields.pattern);

  if (name === '' || hours === null || pattern === null) return null;

  const ids = [...new Set(fields.positionIds)];

  return { name, colour: fields.colour, position_id: ids[0] ?? null, position_ids: ids, hours, pattern };
}

/** A position picked or let go: picked goes to the end, so the first one picked stays the main one. */
export function togglePosition(ids: number[], id: number): number[] {
  return ids.includes(id) ? ids.filter((one) => one !== id) : [...ids, id];
}

/** The positions a person holds besides their main one, which their group already says. A position the page no longer has is left out. */
export function otherPositions(
  person: Pick<RosterPerson, 'position_id' | 'position_ids'>,
  positions: RosterPosition[],
): RosterPosition[] {
  return positionIdsOf(person)
    .slice(1)
    .flatMap((id) => positions.find((position) => position.id === id) ?? []);
}

/** A person once a position is deleted: they keep the rest, and the next one up is their main one. */
export function withoutPositionOf<P extends Pick<RosterPerson, 'position_id' | 'position_ids' | 'position'>>(
  person: P,
  positionId: number,
  positions: RosterPosition[],
): P {
  const held = positionIdsOf(person);

  if (!held.includes(positionId)) return person;

  const left = held.filter((id) => id !== positionId);
  const main = left[0] ?? null;

  return {
    ...person,
    position_id: main,
    position_ids: left,
    position: positions.find((position) => position.id === main)?.name ?? null,
  };
}

/** All of a person's positions in a few words, the main one first: «Бармен, Кальянщик». Null with none. */
export function positionsLabel(
  person: Pick<RosterPerson, 'position_id' | 'position_ids' | 'position'>,
  positions: RosterPosition[],
): string | null {
  const names = positionIdsOf(person).flatMap((id) => positions.find((position) => position.id === id)?.name ?? []);

  if (names.length === 0) return person.position;

  return names.join(', ');
}

/** The position a shift is worked at when it is not the person's main one, for the few letters a cell shows; null at the main one. */
export function shiftOther(
  person: Pick<RosterPerson, 'position_id' | 'position_ids'>,
  shift: Pick<RosterShift, 'position_id'>,
  positions: RosterPosition[],
): RosterPosition | null {
  const at = shiftPosition(person, shift.position_id);

  return at === null || at === positionIdsOf(person)[0] ? null : (positions.find((position) => position.id === at) ?? null);
}

/** The next person's rhythm: a cycle moved on by its working days, so the second of a 2/2 pair is not put on the same days as the first. */
export function nextFrom(pattern: RosterPattern): RosterPattern {
  if (pattern.kind !== 'cycle' || pattern.from === null || pattern.on === null) return pattern;

  return { ...pattern, from: shiftDays(pattern.from, pattern.on) };
}

/** A pattern in a few words, for a chip: «Вручную», «Пн Ср Пт», «2/2 · с 13 нояб.». */
export function patternLabel(pattern: RosterPattern, t: (key: string) => string, lang: string): string {
  if (pattern.kind === 'weekdays' && pattern.weekdays.length > 0) {
    return [...pattern.weekdays]
      .sort((one, two) => one - two)
      .map((weekday) => t(WEEKDAY_LABELS[weekday - 1]))
      .join(' ');
  }

  if (pattern.kind === 'cycle' && pattern.on !== null && pattern.off !== null) {
    const rhythm = `${pattern.on}/${pattern.off}`;

    if (pattern.from === null) return rhythm;

    const date = new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'short' }).format(fromKey(pattern.from));

    return `${rhythm} · ${t('from')} ${date}`;
  }

  return t('By hand');
}
