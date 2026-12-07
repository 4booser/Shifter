import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { calendarApi } from '@/lib/api/calendar';
import { HttpError } from '@/lib/api/http';
import { shiftDays } from '@/lib/calendar/calendar-date';
import { CalendarDayData, DaySave, DaysResponse, EMPTY_SUMMARY, ShiftTemplate, toSavePayload } from '@/lib/calendar/models';
import { ColourScheme, DEFAULT_SETTINGS } from '@/lib/settings/settings';
import { useSettings } from '@/lib/settings/store';
import {
  applyScheme,
  applyToDates,
  catalogueActions,
  clearShifts,
  copyPreviousWeek,
  fillPattern,
  flushOffline,
  loadGrid,
  loadSummary,
  moveShift,
  paintColour,
  paintPattern,
  placeShifts,
  redo,
  rewriteDay,
  saveDay,
  undo,
  useCalendar,
} from '@/lib/store/calendar';
import { PendingDay, offlineQueue } from '@/lib/store/offline';

/*
 * Everything on the calendar that changes several days at once, and the undo
 * of each. The store holds the grid on screen and two days for the clock, so a
 * date outside it reads there as an empty day: a brush that asks the store
 * which way to go takes a month of worked shifts off, and an undo that puts
 * back what the store remembered writes that empty day over the real one.
 *
 * The server here is a map, and every answer is read out of that map. A day
 * saved whole is refused unless it names the version it was built on, the way
 * the real one refuses a screen that has fallen behind.
 */

vi.mock('@/lib/api/calendar', () => ({
  calendarApi: {
    saveDay: vi.fn(),
    days: vi.fn(),
    payouts: vi.fn(),
    bulk: vi.fn(),
    colourDays: vi.fn(),
  },
}));

vi.mock('@/lib/store/offline', () => ({
  offlineQueue: {
    all: vi.fn(),
    put: vi.fn(),
    remove: vi.fn(),
  },
}));

const api = vi.mocked(calendarApi);
const queue = vi.mocked(offlineQueue);

/** A Monday, in the grid the store is put on below. */
const SHOWN = '2026-11-16';
/** Months away from it: never loaded. */
const AWAY = '2026-05-15';

type Entry = DaySave['shifts'][number];

const entry = (shiftId: number, over: Partial<Entry> = {}): Entry => ({
  shift_id: shiftId,
  worked: false,
  needs_cover: false,
  actual_start: null,
  actual_end: null,
  break_minutes: 0,
  revenue: null,
  guests: null,
  zone: 'unset',
  auto_closed: false,
  ...over,
});

/** An evening somebody worked and wrote down: the clock, the takings, the covers, the section, the break. */
const worked = (shiftId: number): Entry =>
  entry(shiftId, {
    worked: true,
    actual_start: '18:10',
    actual_end: '02:30',
    break_minutes: 30,
    revenue: 12000,
    guests: 40,
    zone: 'bar',
  });

const day = (date: string, shifts: (number | Entry)[], over: Record<string, unknown> = {}) =>
  ({
    date,
    version: 1,
    shifts: shifts.map((item) => (typeof item === 'number' ? entry(item) : item)),
    sales: [],
    tips: null,
    tips_cash: null,
    tip_pool: null,
    deductions: 0,
    note: null,
    colour: null,
    ...over,
  }) as unknown as CalendarDayData;

/** What the server has. */
let server: Map<string, CalendarDayData>;

const read = (from: string, to: string): DaysResponse => ({
  ...EMPTY_SUMMARY,
  days: [...server.values()].filter((item) => item.date >= from && item.date <= to),
});

const on = (date: string) => server.get(date) as CalendarDayData;
const shiftsOn = (date: string) => server.get(date)?.shifts.map((item) => item.shift_id);
const entryOn = (date: string, shiftId: number) =>
  toSavePayload(server.get(date)).shifts.find((item) => item.shift_id === shiftId);

/** A template the page knows, as far as showing it on a day needs. */
const template = (id: number, over: Partial<ShiftTemplate> = {}) =>
  ({ id, name: `Shift ${id}`, start_time: '11:00', end_time: '22:00', break_minutes: 0, week_hours: [], archived: false, ...over }) as unknown as ShiftTemplate;

/** Puts on the page what the server has for the given dates, the way a grid read would. */
const show = (...dates: string[]) =>
  useCalendar.setState({
    days: new Map(dates.flatMap((date) => (server.has(date) ? [[date, on(date)] as const] : []))),
  });

/** Lets the reads a write trails behind it come home. */
const settle = async () => {
  for (let turn = 0; turn < 5; turn += 1) await new Promise((resolve) => setTimeout(resolve, 0));
};

/** Another device writes to a day behind this page's back. */
const elsewhere = (date: string, over: Record<string, unknown>) =>
  server.set(date, { ...(server.get(date) ?? day(date, [], { version: 0 })), ...over, version: (server.get(date)?.version ?? 0) + 1 } as CalendarDayData);

/** What the browser keeps in the offline queue, once a test has taken the network away. */
let kept: Map<string, PendingDay>;

/** What the server answered with before the network went. */
let answers: Pick<typeof calendarApi, 'days' | 'bulk' | 'colourDays' | 'saveDay'>;

/** The network gone: nothing the page sends reaches anybody, and the queue holds what it is given. */
const offline = () => {
  const gone = () => Promise.reject(new TypeError('Failed to fetch'));

  vi.stubGlobal('navigator', { onLine: false });
  api.days.mockImplementation(gone);
  api.bulk.mockImplementation(gone);
  api.colourDays.mockImplementation(gone);
  api.saveDay.mockImplementation(gone);

  queue.all.mockImplementation(async () => [...kept.values()]);
  queue.put.mockImplementation(async (entry) => {
    kept.set(entry.date, entry);

    return true;
  });
  queue.remove.mockImplementation(async (date) => {
    kept.delete(date);
  });
};

/** The network back, and the server answering as it did. */
const online = () => {
  vi.stubGlobal('navigator', { onLine: true });
  api.days.mockImplementation(answers.days);
  api.bulk.mockImplementation(answers.bulk);
  api.colourDays.mockImplementation(answers.colourDays);
  api.saveDay.mockImplementation(answers.saveDay);
};

beforeEach(() => {
  vi.clearAllMocks();
  vi.stubGlobal('navigator', { onLine: true });
  vi.stubGlobal('location', { origin: 'http://localhost' });

  server = new Map();

  api.days.mockImplementation(async (from, to) => read(from, to));
  api.payouts.mockResolvedValue([]);

  // The server's own stroke: it adds where the shift is missing, takes off
  // where it stands, moves the version of the days it changed, and says which
  // those were.
  api.bulk.mockImplementation(async (dates, shiftId, mode) =>
    dates.flatMap((date): (CalendarDayData & { changed: boolean })[] => {
      // Taking a shift off a date with no row makes no row, and names none.
      if (mode === 'remove' && !server.has(date)) return [];

      const held = server.get(date) ?? day(date, [], { version: 0 });
      const has = held.shifts.some((item) => item.shift_id === shiftId);

      if ((mode === 'add') === has) return [{ ...held, changed: false }];

      const next = {
        ...held,
        version: (held.version ?? 0) + 1,
        shifts:
          mode === 'add'
            ? [...held.shifts, entry(shiftId)]
            : held.shifts.filter((item) => item.shift_id !== shiftId),
      } as unknown as CalendarDayData;

      server.set(date, next);

      return [{ ...next, changed: true }];
    }),
  );

  // Colour goes on by a stroke of its own. Clearing a colour off a date with
  // no row makes none.
  api.colourDays.mockImplementation(async (days) =>
    days.flatMap(({ date, colour }) => {
      if (!server.has(date) && colour === null) return [];

      const next = { ...(server.get(date) ?? day(date, [], { version: 0 })), colour } as CalendarDayData;

      server.set(date, next);

      return [next];
    }),
  );

  // A day saved whole replaces the day, and is refused where it names a
  // version the day has moved past.
  api.saveDay.mockImplementation(async (date, request) => {
    const held = server.get(date);

    if (request.version !== undefined && request.version !== (held?.version ?? 0)) {
      throw new HttpError(409, 'The day was changed on another device.');
    }

    const { version: _version, shifts, ...rest } = request;
    const next = {
      ...(held ?? day(date, [])),
      ...rest,
      deductions: request.deductions ?? 0,
      shifts: shifts.map((item) => entry(item.shift_id, item)),
      version: (held?.version ?? 0) + 1,
    } as unknown as CalendarDayData;

    server.set(date, next);

    return next;
  });

  queue.all.mockResolvedValue([]);
  queue.put.mockResolvedValue(true);
  queue.remove.mockResolvedValue();

  kept = new Map();
  answers = {
    days: api.days.getMockImplementation() as typeof calendarApi.days,
    bulk: api.bulk.getMockImplementation() as typeof calendarApi.bulk,
    colourDays: api.colourDays.getMockImplementation() as typeof calendarApi.colourDays,
    saveDay: api.saveDay.getMockImplementation() as typeof calendarApi.saveDay,
  };

  useSettings.setState({ settings: { ...DEFAULT_SETTINGS } });

  useCalendar.setState({
    month: { year: 2026, month: 11 },
    selectedDate: SHOWN,
    days: new Map(),
    events: [],
    templates: [template(3), template(7), template(8)],
    dayStatus: new Map(),
    saving: false,
    error: null,
    conflict: null,
    pendingOffline: 0,
    undoStack: [],
    redoStack: [],
    undoVisible: false,
  });
});

afterEach(async () => {
  await settle();

  // The one rule under every test here: a day is never sent whole without the
  // version it was built on. Without one the server takes it as the last word
  // and replaces the day, whatever it held.
  for (const [date, request] of api.saveDay.mock.calls) {
    expect(request.version, `the day ${date} went out whole without a version`).toBeTypeOf('number');
  }
});

describe('the brush', () => {
  it('goes by the day that was pressed, not by the earliest of the run', async () => {
    const [second, third] = [shiftDays(SHOWN, 1), shiftDays(SHOWN, 2)];

    server.set(SHOWN, day(SHOWN, [worked(7)], { tips: 500 }));
    show(SHOWN);

    // Pressed on an empty day and dragged back over one that has the shift.
    await applyToDates([SHOWN, second, third], template(7), third);

    expect(api.bulk.mock.calls).toEqual([[[SHOWN, second, third], 7, 'add']]);
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(shiftsOn(second)).toEqual([7]);
    expect(shiftsOn(third)).toEqual([7]);
    expect(api.saveDay).not.toHaveBeenCalled();
  });

  it('takes the shift off where the pressed day shows it, and leaves the rest of the day', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7), 3], { tips: 500, note: 'keep me' }));
    show(SHOWN);

    await applyToDates([SHOWN], template(7));

    expect(shiftsOn(SHOWN)).toEqual([3]);
    expect(on(SHOWN)).toMatchObject({ tips: 500, note: 'keep me' });
    expect(api.saveDay).not.toHaveBeenCalled();
  });

  it('puts a shift it took off back as it stood', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7), 3], { tips: 500, note: 'keep me' }));
    show(SHOWN);

    await applyToDates([SHOWN], template(7));
    await settle();

    // Another device adds to the day before the undo.
    elsewhere(SHOWN, { tips: 900 });

    await undo();

    // The stroke alone would put a bare shift there: the clock, the takings
    // and the covers go back with it, over the day as it stands now.
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(shiftsOn(SHOWN)).toEqual([3, 7]);
    expect(on(SHOWN)).toMatchObject({ tips: 900, note: 'keep me' });
  });

  it('reads the days outside the grid before it takes a shift off them, and undo puts each back', async () => {
    server.set(SHOWN, day(SHOWN, [7]));
    server.set(AWAY, day(AWAY, [3, worked(7)], { tips: 500, note: 'keep me', version: 6 }));
    show(SHOWN);

    // A selection that runs into another month, and the key of a template.
    await applyToDates([SHOWN, AWAY], template(7), SHOWN);

    expect(shiftsOn(SHOWN)).toEqual([]);
    expect(shiftsOn(AWAY)).toEqual([3]);
    expect(api.saveDay).not.toHaveBeenCalled();

    await settle();
    await undo();

    // The page never held that day. Put back from there it would go back
    // blank: no other shift, no tips, no note.
    expect(shiftsOn(SHOWN)).toEqual([7]);
    expect(shiftsOn(AWAY)).toEqual([3, 7]);
    expect(entryOn(AWAY, 7)).toEqual(worked(7));
    expect(on(AWAY)).toMatchObject({ tips: 500, note: 'keep me' });
  });

  it('adds across days the page does not hold, and undo takes off only what it added', async () => {
    const beside = shiftDays(AWAY, 1);

    server.set(AWAY, day(AWAY, [3], { tips: 500, note: 'keep me' }));
    server.set(beside, day(beside, [worked(7)]));

    await applyToDates([SHOWN, AWAY, beside], template(7), SHOWN);

    expect(shiftsOn(SHOWN)).toEqual([7]);
    expect(shiftsOn(AWAY)).toEqual([3, 7]);
    expect(api.saveDay).not.toHaveBeenCalled();

    await settle();
    api.bulk.mockClear();

    await undo();

    // The third day had the shift before the stroke, and keeps it and its record.
    expect(api.bulk.mock.calls).toEqual([[[AWAY, SHOWN], 7, 'remove']]);
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(shiftsOn(SHOWN)).toEqual([]);
    expect(on(AWAY)).toMatchObject({ tips: 500, note: 'keep me' });
    expect(shiftsOn(AWAY)).toEqual([3]);
    expect(entryOn(beside, 7)).toEqual(worked(7));
  });

  it('leaves alone on undo a shift another device had put there first', async () => {
    const next = shiftDays(SHOWN, 1);

    // The page shows the day empty; the server has had the shift since.
    server.set(next, day(next, [worked(7)]));
    useCalendar.setState({ days: new Map([[next, day(next, [], { version: 0 })]]) });

    await applyToDates([SHOWN, next], template(7), SHOWN);
    await settle();
    api.bulk.mockClear();

    await undo();

    expect(api.bulk.mock.calls).toEqual([[[SHOWN], 7, 'remove']]);
    expect(entryOn(next, 7)).toEqual(worked(7));
  });

  it('shows the stroke at once, and takes it back where the server refuses', async () => {
    server.set(SHOWN, day(SHOWN, [3], { version: 4 }));
    show(SHOWN);

    let refuse = (): void => {};

    api.bulk.mockImplementationOnce(
      () =>
        new Promise((_resolve, reject) => {
          refuse = () => reject(new HttpError(404, 'Shift does not exist.'));
        }),
    );

    const painting = applyToDates([SHOWN], template(7));

    await settle();

    expect(useCalendar.getState().days.get(SHOWN)?.shifts.map((item) => item.shift_id)).toEqual([3, 7]);

    refuse();
    await painting;
    await settle();

    expect(useCalendar.getState().days.get(SHOWN)?.shifts.map((item) => item.shift_id)).toEqual([3]);
    expect(useCalendar.getState().error).toBe('Shift does not exist.');
    expect(useCalendar.getState().undoStack).toHaveLength(0);
    expect(useCalendar.getState().saving).toBe(false);
  });

  it('redoes a stroke that was undone', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7)], { tips: 500 }));
    show(SHOWN);

    await applyToDates([SHOWN], template(7));
    await settle();
    await undo();
    await settle();
    await redo();

    expect(shiftsOn(SHOWN)).toEqual([]);
    expect(on(SHOWN)).toMatchObject({ tips: 500 });

    await settle();
    await undo();

    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
  });
});

describe('the weekly pattern', () => {
  /** Every weekday takes the same template. */
  const everyDay = (templateId: number) =>
    useSettings.setState({
      settings: {
        ...DEFAULT_SETTINGS,
        weekdayShifts: { 0: templateId, 1: templateId, 2: templateId, 3: templateId, 4: templateId, 5: templateId, 6: templateId },
      },
    });

  it('fills only where the shift is missing, and a second fill changes nothing', async () => {
    const dates = [SHOWN, shiftDays(SHOWN, 1), shiftDays(SHOWN, 2), AWAY];

    everyDay(7);
    server.set(SHOWN, day(SHOWN, [worked(7)], { tips: 500 }));
    server.set(AWAY, day(AWAY, [3], { tips: 200, note: 'keep me' }));
    show(SHOWN);

    expect(await fillPattern(dates)).toEqual({ added: 3, already: 1, failed: 0 });
    await settle();

    const after = JSON.stringify([...server]);

    api.bulk.mockClear();

    // The first date has the shift, and the page shows it: what the brush
    // reads as «take them all off».
    expect(await fillPattern(dates)).toEqual({ added: 0, already: 4, failed: 0 });
    expect(api.bulk).not.toHaveBeenCalled();
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(JSON.stringify([...server])).toBe(after);
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
  });

  it('is undone outside the grid by taking off what it added and nothing else', async () => {
    const beside = shiftDays(AWAY, 1);

    everyDay(7);
    server.set(AWAY, day(AWAY, [3], { tips: 200, note: 'keep me', colour: '#112233' }));
    server.set(beside, day(beside, [worked(7)], { tips: 100 }));

    const before = JSON.stringify([on(AWAY).shifts, on(AWAY).tips, on(AWAY).note, on(AWAY).colour, on(beside).shifts, on(beside).tips]);

    await fillPattern([SHOWN, AWAY, beside]);
    await settle();
    await undo();

    expect(api.saveDay).not.toHaveBeenCalled();
    expect(JSON.stringify([on(AWAY).shifts, on(AWAY).tips, on(AWAY).note, on(AWAY).colour, on(beside).shifts, on(beside).tips])).toBe(before);
    expect(shiftsOn(SHOWN)).toEqual([]);
  });

  it('places by the day pressed when it is painted by hand', async () => {
    const tuesday = shiftDays(SHOWN, 1);

    // Mondays take one template and Tuesdays another.
    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, weekdayShifts: { 1: 7, 2: 8 } } });
    server.set(SHOWN, day(SHOWN, [worked(7)]));
    show(SHOWN);

    // Pressed on the empty Tuesday and dragged back over the Monday.
    await paintPattern([SHOWN, tuesday], tuesday);

    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(shiftsOn(tuesday)).toEqual([8]);
    expect(api.saveDay).not.toHaveBeenCalled();
  });

  it('lifts the pattern off again where the day pressed already carries it', async () => {
    const tuesday = shiftDays(SHOWN, 1);

    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, weekdayShifts: { 1: 7, 2: 8 } } });
    server.set(SHOWN, day(SHOWN, [7], { tips: 100 }));
    server.set(tuesday, day(tuesday, [8, 3]));
    show(SHOWN, tuesday);

    await paintPattern([SHOWN, tuesday], SHOWN);

    expect(shiftsOn(SHOWN)).toEqual([]);
    expect(shiftsOn(tuesday)).toEqual([3]);
    expect(on(SHOWN)).toMatchObject({ tips: 100 });

    await settle();
    await undo();

    // One step, both templates.
    expect(shiftsOn(SHOWN)).toEqual([7]);
    expect(shiftsOn(tuesday)).toEqual([3, 8]);
  });
});

describe('repeating last week', () => {
  const before = (days: number) => shiftDays(SHOWN, days - 7);

  it('reads the week before from the server, which the week view never loaded', async () => {
    const [wednesday, friday] = [shiftDays(SHOWN, 2), shiftDays(SHOWN, 4)];

    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, view: 'week' } });

    server.set(before(0), day(before(0), [7]));
    server.set(before(2), day(before(2), [7]));
    server.set(before(4), day(before(4), [8], { tips: 700 }));
    // This Monday has the shift already, with a record on it.
    server.set(SHOWN, day(SHOWN, [worked(7)]));
    show(SHOWN);

    await copyPreviousWeek();

    expect(useCalendar.getState().error).toBeNull();
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(shiftsOn(wednesday)).toEqual([7]);
    expect(shiftsOn(friday)).toEqual([8]);
    // Shifts, not the day: the tips of last Friday stay on last Friday.
    expect(on(friday).tips).toBeNull();
    expect(api.saveDay).not.toHaveBeenCalled();
  });

  it('takes nothing off a week that has them all', async () => {
    server.set(before(0), day(before(0), [7]));
    server.set(SHOWN, day(SHOWN, [worked(7)]));
    show(before(0), SHOWN);

    await copyPreviousWeek();

    expect(api.bulk).not.toHaveBeenCalled();
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(useCalendar.getState().undoStack).toHaveLength(0);
  });

  it('says so where the week before has nothing to copy', async () => {
    await copyPreviousWeek();

    expect(useCalendar.getState().error).toBe('The week before this one has no shifts to copy.');
    expect(api.bulk).not.toHaveBeenCalled();
  });

  it('writes nothing where the week before cannot be read', async () => {
    api.days.mockRejectedValueOnce(new TypeError('Failed to fetch'));

    await copyPreviousWeek();

    expect(api.bulk).not.toHaveBeenCalled();
    expect(useCalendar.getState().error).not.toBeNull();
  });

  it('leaves out a template that has been archived', async () => {
    useCalendar.setState({ templates: [template(7, { archived: true }), template(8)] });
    server.set(before(0), day(before(0), [7, 8]));

    await copyPreviousWeek();

    expect(shiftsOn(SHOWN)).toEqual([8]);
  });
});

describe('carrying a shift to another day', () => {
  const target = shiftDays(SHOWN, 2);

  it('takes the whole record with it, and writes over nothing', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7), 3], { tips: 100, version: 4 }));
    server.set(target, day(target, [8], { tips: 300, note: 'theirs', version: 2 }));
    show(SHOWN, target);

    // Another device has been at both days since the page read them.
    elsewhere(target, { tips: 900 });
    elsewhere(SHOWN, { note: 'typed elsewhere' });

    await moveShift(SHOWN, target, 7, false);

    expect(entryOn(target, 7)).toEqual(worked(7));
    expect(shiftsOn(target)).toEqual([8, 7]);
    expect(on(target)).toMatchObject({ tips: 900, note: 'theirs' });
    expect(shiftsOn(SHOWN)).toEqual([3]);
    expect(on(SHOWN)).toMatchObject({ tips: 100, note: 'typed elsewhere' });
    expect(useCalendar.getState().conflict).toBeNull();
  });

  it('is refused, not written over, where the day moves while it is on its way', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7)], { version: 4 }));
    server.set(target, day(target, [], { tips: 300, version: 2 }));
    show(SHOWN, target);

    const save = api.saveDay.getMockImplementation() as typeof calendarApi.saveDay;

    // Another device saves the day every time this page is about to: a moved
    // day is read again once, and after that it is the person's to settle.
    api.saveDay.mockImplementation(async (date, request) => {
      if (date === target) elsewhere(date, { tips: 555 });

      return save(date, request);
    });

    await moveShift(SHOWN, target, 7, false);
    await settle();

    expect(on(target)).toMatchObject({ tips: 555, shifts: [] });
    expect(useCalendar.getState().conflict?.date).toBe(target);
    // Not taken off the day it came from until it is on the other.
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
  });

  it('leaves both days as they are where the other already has that shift', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7)]));
    server.set(target, day(target, [7]));
    show(SHOWN, target);

    await moveShift(SHOWN, target, 7, false);

    // Dropped onto it, one of the two records would have to go.
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(entryOn(target, 7)).toEqual(entry(7));
    expect(useCalendar.getState().error).toBe('That day already has this shift.');
    expect(useCalendar.getState().undoStack).toHaveLength(0);
  });

  it('is carried back by undo, record and all', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7)], { tips: 100 }));
    server.set(target, day(target, [8], { tips: 300 }));
    show(SHOWN, target);

    await moveShift(SHOWN, target, 7, false);
    await settle();
    await undo();

    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(shiftsOn(target)).toEqual([8]);
    expect(on(SHOWN)).toMatchObject({ tips: 100 });
    expect(on(target)).toMatchObject({ tips: 300 });

    await settle();
    await redo();

    expect(entryOn(target, 7)).toEqual(worked(7));
    expect(shiftsOn(SHOWN)).toEqual([]);
  });

  it('leaves the original where it was when it is a copy', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7)]));
    show(SHOWN);

    await moveShift(SHOWN, target, 7, true);

    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    // A second evening, not the same one twice: the takings stay where they were made.
    expect(entryOn(target, 7)).toEqual(entry(7, { worked: true }));

    await settle();
    await undo();

    expect(shiftsOn(target)).toEqual([]);
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
  });

  it('moves nothing where the shift is no longer on the day it was picked up from', async () => {
    server.set(SHOWN, day(SHOWN, [7]));
    show(SHOWN);

    // Taken off on another device since.
    elsewhere(SHOWN, { shifts: [] });

    await moveShift(SHOWN, target, 7, false);

    expect(shiftsOn(target)).toBeUndefined();
    expect(api.bulk).not.toHaveBeenCalled();
  });
});

describe('clearing shifts', () => {
  it('takes the shifts off and leaves the rest of the day as the server has it', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7), 8], { tips: 500, note: 'keep me' }));
    show(SHOWN);

    // The page is behind: tips typed on another device since.
    elsewhere(SHOWN, { tips: 900 });

    await clearShifts([SHOWN]);

    expect(shiftsOn(SHOWN)).toEqual([]);
    expect(on(SHOWN)).toMatchObject({ tips: 900, note: 'keep me' });
    expect(api.saveDay).not.toHaveBeenCalled();
  });

  it('puts every one back on undo, each as it stood', async () => {
    const next = shiftDays(SHOWN, 1);

    server.set(SHOWN, day(SHOWN, [worked(7), 8], { tips: 500 }));
    server.set(next, day(next, [8]));
    show(SHOWN, next);

    await clearShifts([SHOWN, next]);
    await settle();

    expect(shiftsOn(next)).toEqual([]);

    await undo();

    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(shiftsOn(SHOWN)?.sort()).toEqual([7, 8]);
    expect(shiftsOn(next)).toEqual([8]);
    expect(on(SHOWN)).toMatchObject({ tips: 500 });
  });

  it('clears only the days the page showed with shifts on them', async () => {
    server.set(AWAY, day(AWAY, [worked(7)]));
    server.set(SHOWN, day(SHOWN, [8]));
    show(SHOWN);

    // The count the person agreed to was read off the screen.
    await clearShifts([SHOWN, AWAY]);

    expect(shiftsOn(SHOWN)).toEqual([]);
    expect(entryOn(AWAY, 7)).toEqual(worked(7));
  });
});

describe('colouring days', () => {
  it('paints days the page does not hold, and undo puts back the colours the server had', async () => {
    server.set(AWAY, day(AWAY, [3, worked(7)], { tips: 500, note: 'keep me', colour: '#112233' }));

    await paintColour([SHOWN, AWAY], '#FF5C7A');

    expect(on(AWAY)).toMatchObject({ colour: '#FF5C7A', tips: 500, note: 'keep me' });
    expect(on(SHOWN)).toMatchObject({ colour: '#FF5C7A' });

    await settle();
    api.colourDays.mockClear();

    await undo();

    // A day put back from what the page remembered would go back with no
    // shifts, no tips and no note: the page never read it.
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(api.colourDays.mock.calls).toEqual([[[{ date: AWAY, colour: '#112233' }, { date: SHOWN, colour: null }]]]);
    expect(on(AWAY)).toMatchObject({ colour: '#112233', tips: 500, note: 'keep me' });
    expect(shiftsOn(AWAY)).toEqual([3, 7]);
    expect(on(SHOWN).colour).toBeNull();
  });

  it('paints them again on redo', async () => {
    server.set(AWAY, day(AWAY, [3], { colour: '#112233' }));

    await paintColour([SHOWN, AWAY], '#FF5C7A');
    await settle();
    await undo();
    await settle();
    await redo();

    expect(on(AWAY).colour).toBe('#FF5C7A');
    expect(on(SHOWN).colour).toBe('#FF5C7A');
    expect(shiftsOn(AWAY)).toEqual([3]);
    expect(api.saveDay).not.toHaveBeenCalled();
  });

  it('leaves out of the undo a day that had that colour already', async () => {
    server.set(AWAY, day(AWAY, [3], { colour: '#FF5C7A' }));

    await paintColour([SHOWN, AWAY], '#ff5c7a');
    await settle();
    api.colourDays.mockClear();

    await undo();

    expect(api.colourDays.mock.calls).toEqual([[[{ date: SHOWN, colour: null }]]]);
  });

  it('undoes a scheme laid over months the same way', async () => {
    const scheme: ColourScheme = {
      id: 'week',
      name: 'Week',
      kind: 'weekday',
      byWeekday: { 0: '#FF5C7A', 1: '#FF5C7A', 2: '#FF5C7A', 3: '#FF5C7A', 4: '#FF5C7A', 5: '#FF5C7A', 6: '#FF5C7A' },
      cycle: [],
      cycleFrom: SHOWN,
    };

    server.set(AWAY, day(AWAY, [worked(7)], { tips: 500, note: 'keep me' }));

    await applyScheme(scheme, [AWAY, shiftDays(AWAY, 1), SHOWN]);
    await settle();

    expect(on(AWAY).colour).toBe('#FF5C7A');

    await undo();

    expect(api.saveDay).not.toHaveBeenCalled();
    expect(on(AWAY)).toMatchObject({ colour: null, tips: 500, note: 'keep me' });
    expect(entryOn(AWAY, 7)).toEqual(worked(7));
  });

  it('paints nothing where what is there cannot be asked', async () => {
    api.days.mockRejectedValueOnce(new HttpError(500, 'Internal server error.'));

    await paintColour([SHOWN, AWAY], '#FF5C7A');

    // The colours to put back would be a guess.
    expect(api.colourDays).not.toHaveBeenCalled();
    expect(useCalendar.getState().undoStack).toHaveLength(0);
    expect(useCalendar.getState().error).not.toBeNull();
    expect(useCalendar.getState().days.get(SHOWN)?.colour ?? null).toBeNull();
  });

  it('without a network, colours the days the page holds through the offline queue, and no day it never loaded', async () => {
    server.set(SHOWN, day(SHOWN, [7], { version: 2, tips: 500 }));
    show(SHOWN);
    offline();

    await paintColour([SHOWN, AWAY], '#FF5C7A');
    await settle();

    // The day on screen waits whole, on the version it showed; nothing is
    // guessed for a day the page never loaded.
    expect(queue.put).toHaveBeenCalledTimes(1);
    expect(queue.put.mock.calls[0][0]).toMatchObject({
      date: SHOWN,
      body: { colour: '#FF5C7A', tips: 500, version: 2, shifts: [expect.objectContaining({ shift_id: 7 })] },
    });
    expect(on(SHOWN).colour).toBeNull();
    expect(useCalendar.getState().days.get(SHOWN)?.colour).toBe('#FF5C7A');
    expect(useCalendar.getState().days.has(AWAY)).toBe(false);
    expect(useCalendar.getState().error).not.toBeNull();
    expect(useCalendar.getState().undoStack.at(-1)?.actions).toEqual([
      { kind: 'colour', days: [{ date: SHOWN, colour: null }], was: [{ date: SHOWN, colour: '#FF5C7A' }] },
    ]);
  });

  it('sends a long run in strokes the server will take', async () => {
    const dates = Array.from({ length: 450 }, (_, index) => shiftDays('2026-01-01', index));

    await paintColour(dates, '#FF5C7A');

    expect(api.colourDays.mock.calls.map(([sent]) => sent.length)).toEqual([400, 50]);
  });
});

describe('undoing an edit of one day', () => {
  const typed = (over: Partial<DaySave>) => ({ ...toSavePayload(on(SHOWN)), version: on(SHOWN).version, ...over });

  it('sends the day back on the version the page holds', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7)], { tips: 100, version: 4 }));
    show(SHOWN);

    await saveDay(SHOWN, typed({ tips: 200 }));
    await undo();

    expect(api.saveDay.mock.calls[1][1]).toMatchObject({ tips: 100, version: 5 });
    expect(on(SHOWN)).toMatchObject({ tips: 100, version: 6 });
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));

    await redo();

    expect(on(SHOWN)).toMatchObject({ tips: 200, version: 7 });
  });

  it('asks instead of writing over a day another device changed since', async () => {
    server.set(SHOWN, day(SHOWN, [], { tips: 100, version: 4 }));
    show(SHOWN);

    await saveDay(SHOWN, typed({ tips: 200 }));

    elsewhere(SHOWN, { note: 'theirs' });

    await undo();
    await settle();

    expect(on(SHOWN)).toMatchObject({ tips: 200, note: 'theirs' });
    expect(useCalendar.getState().conflict?.date).toBe(SHOWN);
  });

  it('puts back the day the edit was built on, not an older copy the page held', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7)], { tips: 100, version: 4 }));
    show(SHOWN);

    // The page's copy falls behind: a note typed on another device.
    elsewhere(SHOWN, { note: 'theirs' });

    // Tips put on the day as the server has it, the way the end of a shift does.
    await rewriteDay(
      SHOWN,
      (payload) => {
        payload.tips = 300;

        return true;
      },
      { undoable: true },
    );

    expect(on(SHOWN)).toMatchObject({ tips: 300, note: 'theirs' });

    await undo();

    expect(on(SHOWN)).toMatchObject({ tips: 100, note: 'theirs' });
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
  });

  it('keeps no undo for an edit the server refused', async () => {
    server.set(SHOWN, day(SHOWN, [], { tips: 100, version: 4 }));
    show(SHOWN);

    const mine = typed({ tips: 200 });

    elsewhere(SHOWN, { note: 'theirs' });

    await saveDay(SHOWN, mine);
    await settle();

    expect(useCalendar.getState().conflict?.date).toBe(SHOWN);
    expect(useCalendar.getState().undoStack).toHaveLength(0);

    // The person keeps the other side; undo has nothing of theirs to write over it.
    useCalendar.setState({ conflict: null });
    await undo();

    expect(api.saveDay).toHaveBeenCalledTimes(1);
    expect(on(SHOWN)).toMatchObject({ tips: 100, note: 'theirs' });
  });

  it('remembers nothing of a day the page does not hold', async () => {
    // The panel can still be on a date the grid has moved away from.
    await saveDay(AWAY, { ...toSavePayload(undefined), tips: 200, version: 0 });

    expect(useCalendar.getState().undoStack).toHaveLength(0);

    await undo();

    expect(api.saveDay).toHaveBeenCalledTimes(1);
    expect(on(AWAY)).toMatchObject({ tips: 200 });
  });

  it('goes out on the version the edit left the day at once the page has moved on', async () => {
    server.set(SHOWN, day(SHOWN, [worked(7)], { tips: 100, version: 4 }));
    show(SHOWN);

    await saveDay(SHOWN, typed({ tips: 200 }));

    // Another month on screen: the day is no longer held.
    useCalendar.setState({ month: { year: 2026, month: 5 }, days: new Map() });

    await undo();

    expect(on(SHOWN)).toMatchObject({ tips: 100 });
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));

    await redo();

    expect(on(SHOWN)).toMatchObject({ tips: 200 });
  });

  it('asks about a day the page has moved on from, where it was changed since', async () => {
    server.set(SHOWN, day(SHOWN, [], { tips: 100, version: 4 }));
    show(SHOWN);

    await saveDay(SHOWN, typed({ tips: 200 }));

    useCalendar.setState({ month: { year: 2026, month: 5 }, days: new Map() });
    elsewhere(SHOWN, { note: 'theirs', shifts: [worked(7)] });

    await undo();
    await settle();

    expect(on(SHOWN)).toMatchObject({ tips: 200, note: 'theirs' });
    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(useCalendar.getState().conflict?.date).toBe(SHOWN);
  });
});

describe('an undo that does not go through', () => {
  const busy = () => new HttpError(503, 'Service unavailable.');

  /** The next read of the server itself, past any copy, is answered with this instead. */
  const nextFreshRead = (error: Error) => {
    const answer = api.days.getMockImplementation() as typeof calendarApi.days;
    let thrown = false;

    api.days.mockImplementation(async (from, to, options) => {
      if (!thrown && options?.fresh === true) {
        thrown = true;

        throw error;
      }

      return answer(from, to, options);
    });
  };

  it('stays on the stack when its first request is answered 503, and goes through when pressed again', async () => {
    server.set(SHOWN, day(SHOWN, [3]));
    show(SHOWN);

    await applyToDates([SHOWN], template(7));
    await settle();

    expect(shiftsOn(SHOWN)).toEqual([3, 7]);

    nextFreshRead(busy());
    await undo();
    await settle();

    // The shift is still there, and so is the way to take it off.
    expect(shiftsOn(SHOWN)).toEqual([3, 7]);
    expect(useCalendar.getState().undoStack).toHaveLength(1);
    expect(useCalendar.getState().redoStack).toHaveLength(0);

    await undo();

    expect(shiftsOn(SHOWN)).toEqual([3]);
    expect(useCalendar.getState().undoStack).toHaveLength(0);
    expect(useCalendar.getState().redoStack).toHaveLength(1);

    await settle();
    await redo();

    expect(shiftsOn(SHOWN)).toEqual([3, 7]);
  });

  it('keeps on the stack what is left of it where it falls short halfway, and takes back what went through', async () => {
    // Worked as a past shift is by default, so each goes back by the stroke alone.
    server.set(SHOWN, day(SHOWN, [entry(7, { worked: true }), entry(8, { worked: true })], { tips: 500 }));
    show(SHOWN);

    await clearShifts([SHOWN]);
    await settle();

    expect(shiftsOn(SHOWN)).toEqual([]);
    expect(useCalendar.getState().undoStack.at(-1)?.actions).toHaveLength(2);

    const answer = api.bulk.getMockImplementation() as typeof calendarApi.bulk;
    let thrown = false;

    // The second of the two strokes runs into a server that is not taking requests.
    api.bulk.mockImplementation(async (dates, shiftId, mode) => {
      if (!thrown && shiftId === 7 && mode === 'add') {
        thrown = true;

        throw busy();
      }

      return answer(dates, shiftId, mode);
    });

    await undo();
    await settle();

    expect(shiftsOn(SHOWN)).toEqual([8]);

    const { undoStack, redoStack } = useCalendar.getState();

    expect(undoStack).toHaveLength(1);
    expect(undoStack[0].actions).toEqual([expect.objectContaining({ kind: 'stroke', templateId: 7, dates: [SHOWN], mode: 'add' })]);
    expect(redoStack).toHaveLength(1);
    expect(redoStack[0].actions).toEqual([expect.objectContaining({ kind: 'stroke', templateId: 8, mode: 'remove' })]);

    await undo();

    expect(shiftsOn(SHOWN)?.sort()).toEqual([7, 8]);
    expect(on(SHOWN)).toMatchObject({ tips: 500 });
    expect(useCalendar.getState().undoStack).toHaveLength(0);
    expect(useCalendar.getState().redoStack).toHaveLength(2);

    await settle();
    await redo();
    await settle();
    await redo();

    expect(shiftsOn(SHOWN)).toEqual([]);
  });

  it('is not kept where the server turns it down for good', async () => {
    server.set(SHOWN, day(SHOWN, [3]));
    show(SHOWN);

    await applyToDates([SHOWN], template(7));
    await settle();

    // The shift has been deleted since: every press would get the same answer
    // and keep every older step out of reach.
    api.bulk.mockRejectedValueOnce(new HttpError(404, 'Shift does not exist.'));

    await undo();
    await settle();

    expect(useCalendar.getState().error).toBe('Shift does not exist.');
    expect(useCalendar.getState().undoStack).toHaveLength(0);
    expect(useCalendar.getState().redoStack).toHaveLength(0);
  });

  it('leaves nothing to redo where a fresh change was made while it was on its way', async () => {
    const next = shiftDays(SHOWN, 1);

    server.set(SHOWN, day(SHOWN, [3]));
    show(SHOWN, next);

    await applyToDates([SHOWN], template(7));
    await settle();

    const answer = api.bulk.getMockImplementation() as typeof calendarApi.bulk;
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));

    api.bulk.mockImplementationOnce(async (dates, shiftId, mode) => {
      await held;

      return answer(dates, shiftId, mode);
    });

    const undoing = undo();

    await settle();
    await applyToDates([next], template(8));

    release();
    await undoing;
    await settle();

    expect(shiftsOn(SHOWN)).toEqual([3]);
    expect(shiftsOn(next)).toEqual([8]);
    // Redone, the stroke would go over the change made after it was undone.
    expect(useCalendar.getState().redoStack).toHaveLength(0);
    expect(useCalendar.getState().undoStack.map((step) => step.actions)).toEqual([
      [expect.objectContaining({ kind: 'stroke', templateId: 8, dates: [next], mode: 'remove' })],
    ]);
  });

  it('is not put back where it was refused over a day changed since, and the person chose a side', async () => {
    server.set(SHOWN, day(SHOWN, [], { tips: 100, version: 4 }));
    show(SHOWN);

    await saveDay(SHOWN, { ...toSavePayload(on(SHOWN)), version: 4, tips: 200 });

    elsewhere(SHOWN, { note: 'theirs' });

    await undo();
    await settle();

    expect(useCalendar.getState().conflict?.date).toBe(SHOWN);

    // Theirs is kept. Pressed again, the undo would write over what was chosen.
    await catalogueActions.dropConflict();
    await settle();

    expect(useCalendar.getState().undoStack).toHaveLength(0);
    expect(useCalendar.getState().redoStack).toHaveLength(0);

    const sent = api.saveDay.mock.calls.length;

    await undo();

    expect(api.saveDay).toHaveBeenCalledTimes(sent);
    expect(on(SHOWN)).toMatchObject({ tips: 200, note: 'theirs' });
  });

  it('counts an undo of an edit held in the queue as done, to be redone from there', async () => {
    server.set(SHOWN, day(SHOWN, [], { tips: 100, version: 4 }));
    show(SHOWN);

    await saveDay(SHOWN, { ...toSavePayload(on(SHOWN)), version: 4, tips: 200 });

    api.saveDay.mockRejectedValueOnce(busy());

    await undo();
    await settle();

    // It goes out by itself once the server takes requests again.
    expect(queue.put).toHaveBeenCalledWith(expect.objectContaining({ date: SHOWN, body: expect.objectContaining({ tips: 100 }) }));
    expect(useCalendar.getState().undoStack).toHaveLength(0);
    expect(useCalendar.getState().redoStack).toHaveLength(1);
  });
});

describe('carrying a shift whose day waits in the offline queue', () => {
  const target = shiftDays(SHOWN, 2);

  it('takes the hours and the takings typed without a network along with it', async () => {
    server.set(SHOWN, day(SHOWN, [7], { version: 3 }));
    server.set(target, day(target, [8], { version: 2 }));
    show(SHOWN, target);

    // Typed with no network: the evening's hours and takings, and the tips.
    const base = toSavePayload(on(SHOWN));
    const typed: DaySave = { ...base, version: 3, tips: 250, shifts: [worked(7)] };

    queue.all.mockResolvedValue([{ date: SHOWN, body: typed, queuedAt: 1, base }]);
    useCalendar.setState({ pendingOffline: 1 });

    await moveShift(SHOWN, target, 7, false);
    await settle();

    expect(entryOn(target, 7)).toEqual(worked(7));
    expect(shiftsOn(target)).toEqual([8, 7]);
    expect(shiftsOn(SHOWN)).toEqual([]);
    // What else was typed on the day it left lands with it, and the copy is done with.
    expect(on(SHOWN)).toMatchObject({ tips: 250 });
    expect(queue.remove).toHaveBeenCalledWith(SHOWN);
  });
});

describe('the brush without a network', () => {
  const next = shiftDays(SHOWN, 1);

  /** The page as it stood before the network went: the grid and its totals read. */
  const opened = async () => {
    server.set(SHOWN, day(SHOWN, [3], { tips: 500 }));
    await loadGrid();
    await loadSummary();
    expect(useCalendar.getState().days.get(SHOWN)?.shifts.map((item) => item.shift_id)).toEqual([3]);
  };

  const shown = (date: string) => useCalendar.getState().days.get(date)?.shifts.map((item) => item.shift_id);

  it('puts each day in the offline queue on the version it showed, and the queue sends them once the network is back', async () => {
    await opened();
    offline();

    // Pressed on a day with another shift on it, and dragged onto an empty one.
    await applyToDates([SHOWN, next], template(7), SHOWN);
    await settle();

    expect(kept.get(SHOWN)?.body).toMatchObject({ version: 1, tips: 500 });
    expect(kept.get(SHOWN)?.body.shifts.map((item) => item.shift_id)).toEqual([3, 7]);
    expect(kept.get(next)?.body).toMatchObject({ version: 0 });
    expect(kept.get(next)?.body.shifts.map((item) => item.shift_id)).toEqual([7]);

    // The page keeps them, counts them, and says nothing went wrong: the
    // reads after the stroke could not be made, and what is on screen stays.
    expect(shown(SHOWN)).toEqual([3, 7]);
    expect(shown(next)).toEqual([7]);
    expect(useCalendar.getState()).toMatchObject({ pendingOffline: 2, error: null, summaryStatus: 'ready' });
    expect(useCalendar.getState().dayStatus.get(SHOWN)).toBe('queued');
    expect(useCalendar.getState().undoStack.at(-1)?.actions).toEqual([
      expect.objectContaining({ kind: 'stroke', templateId: 7, dates: [SHOWN, next], mode: 'remove' }),
    ]);

    // Nothing reached the server.
    expect(shiftsOn(SHOWN)).toEqual([3]);
    expect(server.has(next)).toBe(false);

    online();
    await flushOffline();
    await settle();

    expect(shiftsOn(SHOWN)).toEqual([3, 7]);
    expect(on(SHOWN)).toMatchObject({ tips: 500 });
    expect(shiftsOn(next)).toEqual([7]);
    expect(kept.size).toBe(0);
    expect(useCalendar.getState().pendingOffline).toBe(0);
  });

  it('goes over a day that moved on another device meanwhile without taking back what was written there', async () => {
    await opened();
    offline();

    await applyToDates([SHOWN], template(7), SHOWN);
    await settle();

    // Written elsewhere while this page had no network.
    elsewhere(SHOWN, { tips: 900, note: 'from the phone' });

    online();
    await flushOffline();
    await settle();

    // Refused on its old version, replayed over the new one: the stroke and
    // the phone's edit both stand.
    expect(shiftsOn(SHOWN)).toEqual([3, 7]);
    expect(on(SHOWN)).toMatchObject({ tips: 900, note: 'from the phone' });
    expect(useCalendar.getState().conflict).toBeNull();
    expect(kept.size).toBe(0);
  });

  it('takes a shift off the same way, and puts back what it carried on undo', async () => {
    server.set(SHOWN, day(SHOWN, [3, worked(7)], { tips: 500 }));
    await loadGrid();
    offline();

    await applyToDates([SHOWN], template(7), SHOWN);
    await settle();

    expect(kept.get(SHOWN)?.body.shifts.map((item) => item.shift_id)).toEqual([3]);
    expect(shown(SHOWN)).toEqual([3]);

    // Undone before the network is back: the copy in the queue is what changes.
    await undo();
    await settle();

    expect(kept.get(SHOWN)?.body.shifts).toEqual([expect.objectContaining({ shift_id: 3 }), worked(7)]);

    online();
    await flushOffline();
    await settle();

    expect(entryOn(SHOWN, 7)).toEqual(worked(7));
    expect(kept.size).toBe(0);
  });

  it('is taken back by an undo made once the network is back, before the queue went', async () => {
    await opened();
    offline();

    await applyToDates([SHOWN], template(7), SHOWN);
    await settle();

    // Back, and undone at once, while the copy is still waiting: the server
    // has no shift to take off, and the copy sent after would put it on.
    online();
    await undo();
    await settle();
    await flushOffline();
    await settle();

    expect(shiftsOn(SHOWN)).toEqual([3]);
    expect(kept.size).toBe(0);
  });

  it('leaves a day outside the grid alone, and says so', async () => {
    await opened();
    offline();

    await applyToDates([SHOWN, AWAY], template(7), SHOWN);
    await settle();

    expect([...kept.keys()]).toEqual([SHOWN]);
    expect(useCalendar.getState().error).not.toBeNull();
    expect(shown(SHOWN)).toEqual([3, 7]);
  });

  it('still goes by the server where the browser calls itself offline and the server answered', async () => {
    await opened();
    vi.stubGlobal('navigator', { onLine: false });
    api.bulk.mockRejectedValueOnce(new HttpError(500, 'Internal server error.'));

    await applyToDates([SHOWN], template(7), SHOWN);
    await settle();

    // A refusal is not a missing network: nothing waits to be sent again.
    expect(queue.put).not.toHaveBeenCalled();
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(useCalendar.getState().error).not.toBeNull();
    expect(shown(SHOWN)).toEqual([3]);
    expect(shiftsOn(SHOWN)).toEqual([3]);
  });

  it('still goes by the server where it only asked for a pause', async () => {
    await opened();
    api.bulk.mockRejectedValueOnce(new HttpError(503, 'Service unavailable.'));

    await applyToDates([SHOWN], template(7), SHOWN);
    await settle();

    // Said, and drawn back: pressed again, it goes.
    expect(kept.size).toBe(0);
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(useCalendar.getState().error).not.toBeNull();
    expect(shiftsOn(SHOWN)).toEqual([3]);
  });
});

describe('a stroke over a day whose edit waits in the offline queue', () => {
  /** An edit typed with no network, waiting in the queue; the network back, and the page on what it read before. */
  const queuedEdit = async (over: Partial<DaySave>) => {
    server.set(SHOWN, day(SHOWN, [3]));
    await loadGrid();
    offline();
    await saveDay(SHOWN, { ...toSavePayload(on(SHOWN)), version: 1, ...over });
    await settle();
    expect(kept.has(SHOWN)).toBe(true);
    online();
  };

  it('built while the copy is on its way, goes over what the copy left rather than over the day before it', async () => {
    await queuedEdit({ tips: 250 });

    // The copy goes out and is held on the wire while the brush is pressed.
    let release!: () => void;
    const gate = new Promise<void>((resolve) => (release = resolve));

    api.saveDay.mockImplementationOnce(async (...args) => {
      await gate;

      return answers.saveDay(...args);
    });

    const flushing = flushOffline();

    await settle();

    const painting = applyToDates([SHOWN], template(7), SHOWN);

    await settle();
    release();
    await flushing;
    await painting;
    await settle();

    // Not refused as somebody else's edit: the copy that just landed is this page's own.
    expect(useCalendar.getState().conflict).toBeNull();
    expect(shiftsOn(SHOWN)).toEqual([3, 7]);
    expect(on(SHOWN)).toMatchObject({ tips: 250 });
    expect(kept.size).toBe(0);
  });

  it('of a colour the copy already has leaves undo nothing to take back', async () => {
    await queuedEdit({ colour: '#FF5C7A' });

    await paintColour([SHOWN], '#FF5C7A');
    await settle();

    // Undo would have written the server's old colour over the copy.
    expect(useCalendar.getState().undoStack.map((step) => step.label)).not.toContain('Coloured days');
    expect(kept.get(SHOWN)?.body.colour).toBe('#FF5C7A');

    await flushOffline();
    await settle();

    expect(on(SHOWN).colour).toBe('#FF5C7A');
  });

  it('of a colour the copy took off puts it back, and undo puts back the copy’s', async () => {
    const blue = '#3B82F6';
    const red = '#FF5C7A';

    // Blue on the server; red in the copy, typed with no network.
    server.set(SHOWN, day(SHOWN, [3], { colour: blue }));
    await loadGrid();
    offline();
    await saveDay(SHOWN, { ...toSavePayload(on(SHOWN)), version: 1, colour: red });
    await settle();
    expect(kept.get(SHOWN)?.body.colour).toBe(red);
    online();

    // Measured by the server the day was blue already, and nothing was written.
    await paintColour([SHOWN], blue);
    await settle();
    await flushOffline();
    await settle();

    expect(useCalendar.getState().days.get(SHOWN)?.colour).toBe(blue);
    expect(on(SHOWN).colour).toBe(blue);

    await undo();
    await settle();
    await flushOffline();
    await settle();

    expect(on(SHOWN).colour).toBe(red);
  });

  it('of the pattern filled over a shift the copy took off puts it back', async () => {
    server.set(SHOWN, day(SHOWN, [3, 7]));
    await loadGrid();
    offline();

    const payload = toSavePayload(on(SHOWN));

    await saveDay(SHOWN, { ...payload, version: 1, shifts: payload.shifts.filter((item) => item.shift_id !== 7) });
    await settle();
    expect(kept.get(SHOWN)?.body.shifts.map((item) => item.shift_id)).toEqual([3]);
    online();
    useCalendar.setState({ templates: [template(7)] });

    // The server still has it, so by the server it was there already, and the copy then took it off.
    expect(await placeShifts([{ date: SHOWN, templateId: 7 }])).toEqual({ added: 1, already: 0, failed: 0 });
    await settle();
    await flushOffline();
    await settle();

    expect(shiftsOn(SHOWN)).toEqual([3, 7]);
    expect(useCalendar.getState().days.get(SHOWN)?.shifts.map((item) => item.shift_id)).toEqual([3, 7]);
    expect(kept.size).toBe(0);
  });

  it('of a colour refused because the day moved elsewhere shows the other side, as the question asks about it', async () => {
    await queuedEdit({ tips: 250 });

    // Written on the phone since this page last read the day.
    elsewhere(SHOWN, { note: 'from the phone' });

    await paintColour([SHOWN], '#FF5C7A');
    await settle();

    expect(useCalendar.getState().conflict?.date).toBe(SHOWN);
    expect(useCalendar.getState().days.get(SHOWN)).toMatchObject({ version: 2, note: 'from the phone' });
  });
});
