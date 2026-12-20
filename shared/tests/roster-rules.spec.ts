/* The cases the server and both clients are held to, run through the one TypeScript copy. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import {
  BATCH_MAX,
  CYCLE_MAX,
  Defaults,
  HoursLike,
  HoursPair,
  MOST_PEOPLE,
  MOST_ROSTERS,
  NAME_MAX,
  PatternLike,
  POSITIONS_MAX,
  POSITION_MAX,
  PositionLike,
  ShiftLike,
  TITLE_MAX,
  WeekHoursLike,
  byPosition,
  defaultHours,
  hasUsualTime,
  openOn,
  positionGroups,
  positionIdsOf,
  positionShort,
  restamp,
  shiftPosition,
  venueLine,
  worksOn,
} from '../roster/roster-rules';

interface Side {
  venue: string;
  people: { id: number; position_id: number | null; position_ids?: number[]; hours: HoursLike }[];
  /** Absent means the shared ones. */
  positions?: PositionLike[];
}

/** The sections the TypeScript copy runs; fill is the server's alone. */
interface Cases {
  limits: Record<string, number>;
  venues: Record<string, WeekHoursLike[]>;
  positions: PositionLike[];
  default_hours: {
    name: string;
    venue: string;
    date: string;
    person: { position_id: number | null; hours: HoursLike };
    expect: HoursPair | null;
  }[];
  works_on: { name: string; pattern: PatternLike; month: string; expect: string[] }[];
  open_on: { name: string; venue: string; date: string; expect: boolean }[];
  venue_line: { name: string; venue: string; ru: string | null; uk: string | null }[];
  order: { name: string; people: { id: number; position_id: number | null; position_ids?: number[] }[]; expect: number[] }[];
  restamp: {
    name: string;
    today: string;
    before: Side;
    after: Side;
    shifts: ShiftLike[];
    expect: { restamped: number; shifts: ShiftLike[] };
  }[];
}

const CASES: Cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../roster/roster-rules.cases.json'), 'utf8'),
);

/** Every date of a yyyy-MM, worked out without a Date walk that a clock change could trip. */
const daysOf = (month: string): string[] => {
  const [year, number] = month.split('-').map(Number);
  const last = new Date(Date.UTC(year, number, 0)).getUTCDate();

  return Array.from({ length: last }, (_, at) => `${month}-${`${at + 1}`.padStart(2, '0')}`);
};

const sideOf = ({ venue, people, positions }: Side): Defaults => ({
  venue_hours: CASES.venues[venue],
  positions: positions ?? CASES.positions,
  people,
});

const INHERIT: HoursLike = { mode: 'inherit', start_time: null, end_time: null, week_hours: [] };

describe('the shared roster cases', () => {
  it('has every section it is meant to run', () => {
    for (const section of ['default_hours', 'works_on', 'open_on', 'venue_line', 'order', 'restamp'] as const) {
      expect(CASES[section].length, section).toBeGreaterThan(0);
    }
  });

  it('holds the clients to the limits the server holds itself to', () => {
    // Both clients read these constants; the server checks the same section
    // against its own (RosterSharedCasesTests). A limit moved on one side only
    // fails one of the two.
    expect({
      title_max: TITLE_MAX,
      name_max: NAME_MAX,
      position_max: POSITION_MAX,
      most_rosters: MOST_ROSTERS,
      most_people: MOST_PEOPLE,
      positions_max: POSITIONS_MAX,
      cycle_max: CYCLE_MAX,
      batch_max: BATCH_MAX,
    }).toEqual(CASES.limits);
  });

  describe('default_hours', () => {
    it.each(CASES.default_hours)('$name', ({ venue, date, person, expect: want }) => {
      expect(defaultHours(person, CASES.positions, CASES.venues[venue], date)).toEqual(want);
    });
  });

  describe('works_on', () => {
    it.each(CASES.works_on)('$name', ({ pattern, month, expect: want }) => {
      expect(daysOf(month).filter((date) => worksOn(pattern, date))).toEqual(want);
    });
  });

  describe('open_on', () => {
    it.each(CASES.open_on)('$name', ({ venue, date, expect: want }) => {
      expect(openOn(CASES.venues[venue], date)).toBe(want);
    });
  });

  describe('venue_line', () => {
    it.each(CASES.venue_line)('$name', ({ venue, ru, uk }) => {
      expect(venueLine(CASES.venues[venue], 'ru')).toBe(ru);
      expect(venueLine(CASES.venues[venue], 'uk')).toBe(uk);
    });
  });

  describe('order', () => {
    it.each(CASES.order)('$name', ({ people, expect: want }) => {
      expect(byPosition(people, CASES.positions).map((person) => person.id)).toEqual(want);
    });
  });

  describe('restamp', () => {
    it.each(CASES.restamp)('$name', ({ today, before, after, shifts, expect: want }) => {
      expect(restamp(shifts, sideOf(before), sideOf(after), today)).toEqual(want);
    });
  });

  it('writes the venue line in English too', () => {
    expect(venueLine(CASES.venues.bar, 'en')).toBe('Mon–Thu 12:00–00:00 · Fri–Sat 12:00–02:00 · Sun closed');
    expect(venueLine(CASES.venues.shut_early_week, 'en')).toBe('Mon–Tue closed · Wed–Sun 12:00–00:00');
    expect(venueLine(CASES.venues.none, 'en')).toBeNull();
  });

  it('knows when nothing gives anybody a time', () => {
    const on = (position_id: number | null, hours: HoursLike = INHERIT) => [{ position_id, hours }];
    const own: HoursLike = { mode: 'own', start_time: '09:00', end_time: '17:00', week_hours: [] };

    expect(hasUsualTime([], CASES.positions, CASES.venues.bar)).toBe(false);
    expect(hasUsualTime(on(null), CASES.positions, CASES.venues.none)).toBe(false);
    expect(hasUsualTime(on(3), CASES.positions, CASES.venues.bar)).toBe(false);
    expect(hasUsualTime(on(2), CASES.positions, CASES.venues.none)).toBe(false);
    expect(hasUsualTime(on(99), CASES.positions, CASES.venues.none)).toBe(false);

    expect(hasUsualTime(on(null), CASES.positions, CASES.venues.bar)).toBe(true);
    expect(hasUsualTime(on(2), CASES.positions, CASES.venues.saturday_only)).toBe(true);
    expect(hasUsualTime(on(1), CASES.positions, CASES.venues.none)).toBe(true);
    expect(hasUsualTime(on(3, own), CASES.positions, CASES.venues.none)).toBe(true);

    // A position with no set time first and one with hours second: the second gives a time.
    expect(hasUsualTime([{ position_id: 3, position_ids: [3, 1], hours: INHERIT }], CASES.positions, CASES.venues.none)).toBe(true);
  });

  it('reads a day at a position the person still holds, and at their main one otherwise', () => {
    const person = { position_id: 4, position_ids: [4, 1] };

    expect(positionIdsOf(person)).toEqual([4, 1]);
    expect(positionIdsOf({ position_id: 2 })).toEqual([2]);
    expect(positionIdsOf({ position_id: null })).toEqual([]);
    expect(shiftPosition(person, 1)).toBe(1);
    expect(shiftPosition(person, 2)).toBe(4);
    expect(shiftPosition(person, null)).toBe(4);
    expect(shiftPosition(person, undefined)).toBe(4);
    expect(shiftPosition({ position_id: null, position_ids: [] }, 3)).toBeNull();
  });

  it('cuts a position to the few letters a cell has room for', () => {
    expect(positionShort('Кальянщик')).toBe('Кал');
    expect(positionShort(' Бар ')).toBe('Бар');
    // One letter as a reader sees it, however many code points: the server cuts the same.
    expect(positionShort('👩‍🍳 Повар')).toBe('👩‍🍳 П');
    expect(positionShort('Су')).toBe('Су');
  });

  it('cuts the same order into groups, the people with no position last', () => {
    const groups = positionGroups(CASES.order[0].people, CASES.positions);

    expect(groups.map(({ position, people }) => [position?.name ?? null, people.map((person) => person.id)])).toEqual([
      ['Бар', [7]],
      ['Кальяны', [5, 8]],
      ['Кухня', [9]],
      [null, [6, 10]],
    ]);
  });
});
