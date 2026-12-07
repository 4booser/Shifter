import { beforeEach, describe, expect, it, vi } from 'vitest';

import { calendarApi } from '@/lib/api/calendar';
import { HttpError } from '@/lib/api/http';
import { shiftDays } from '@/lib/calendar/calendar-date';
import {
  CalendarDayData,
  CalendarEvent,
  DaysResponse,
  EMPTY_SUMMARY,
  EventSave,
  ShiftTemplate,
  toSavePayload,
} from '@/lib/calendar/models';
import { daySettled, placeOnCalendar, placeShifts, redo, saveDay, undo, useCalendar } from '@/lib/store/calendar';
import { offlineQueue } from '@/lib/store/offline';

/*
 * The write path of every import and every generator. The store holds the grid
 * on screen and two days for the clock, so anything that decides from it, or
 * builds a day out of it to save whole, behaves one way in the month on screen
 * and another outside it: the second import took the first one off again, and
 * a day in another month went back blank with a shift on top. Here the server
 * is a map, and every answer is read out of that map.
 */

vi.mock('@/lib/api/calendar', () => ({
  calendarApi: {
    saveDay: vi.fn(),
    days: vi.fn(),
    payouts: vi.fn(),
    bulk: vi.fn(),
    createEvent: vi.fn(),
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

/** In the grid the store is put on below. */
const SHOWN = '2026-11-16';
/** Months away from it: never loaded. */
const AWAY = '2026-05-15';

const entry = (shiftId: number, over: Record<string, unknown> = {}) => ({
  shift_id: shiftId,
  worked: true,
  needs_cover: false,
  actual_start: null,
  actual_end: null,
  break_minutes: 0,
  revenue: null,
  guests: null,
  zone: 'unset',
  ...over,
});

const day = (date: string, shifts: number[], over: Record<string, unknown> = {}) =>
  ({
    date,
    version: 1,
    shifts: shifts.map((id) => entry(id)),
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
let events: CalendarEvent[];

const read = (from: string, to: string): DaysResponse => ({
  ...EMPTY_SUMMARY,
  days: [...server.values()].filter((item) => item.date >= from && item.date <= to),
  events: events.filter((item) => item.start_date <= to && item.end_date >= from),
});

const shiftsOn = (date: string) => server.get(date)?.shifts.map((item) => item.shift_id);

const on = (templateId: number, ...dates: string[]) => dates.map((date) => ({ date, templateId }));

/** A template the page knows, as far as showing it on a day needs. */
const template = (id: number) =>
  ({ id, name: 'Вечер', start_time: '11:00', end_time: '22:00', break_minutes: 0, week_hours: [] }) as unknown as ShiftTemplate;

/** Holds back every read but the fresh one, to look at the page between a stroke and the read that follows it. */
const holdReloads = () =>
  api.days.mockImplementation((from, to, options) =>
    options?.fresh === true ? Promise.resolve(read(from, to)) : new Promise<DaysResponse>(() => {}),
  );

beforeEach(() => {
  vi.clearAllMocks();
  vi.stubGlobal('navigator', { onLine: true });
  vi.stubGlobal('location', { origin: 'http://localhost' });

  server = new Map();
  events = [];

  api.days.mockImplementation(async (from, to) => read(from, to));
  api.payouts.mockResolvedValue([]);

  // The server's own stroke: it adds where the shift is missing, takes off
  // where it stands, and moves the version of the days it changed.
  api.bulk.mockImplementation(async (dates, shiftId, mode) =>
    dates.flatMap((date) => {
      // Taking a shift off a date with no row makes no row, and names none.
      if (mode === 'remove' && !server.has(date)) return [];

      const held = server.get(date) ?? day(date, [], { version: 0 });
      const has = held.shifts.some((item) => item.shift_id === shiftId);

      if ((mode === 'add') === has) return [held];

      const next = {
        ...held,
        version: (held.version ?? 0) + 1,
        shifts:
          mode === 'add'
            ? [...held.shifts, entry(shiftId)]
            : held.shifts.filter((item) => item.shift_id !== shiftId),
      } as unknown as CalendarDayData;

      server.set(date, next);

      return [next];
    }),
  );

  api.createEvent.mockImplementation(async (request: EventSave) => {
    const made = { ...request, id: events.length + 1, name: request.name.trim(), days: 1 } as unknown as CalendarEvent;

    events.push(made);

    return made;
  });

  queue.all.mockResolvedValue([]);
  queue.put.mockResolvedValue(true);
  queue.remove.mockResolvedValue();

  useCalendar.setState({
    month: { year: 2026, month: 11 },
    days: new Map(),
    events: [],
    templates: [],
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

describe('placing shifts', () => {
  it('adds to a day the page never loaded without sending the day', async () => {
    server.set(AWAY, day(AWAY, [3], { tips: 500, note: 'keep me' }));

    const placed = await placeShifts(on(7, AWAY));

    // A whole day sent from here would be a blank one with a shift on it.
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(api.days).toHaveBeenCalledWith(AWAY, AWAY, { fresh: true });
    expect(api.bulk.mock.calls).toEqual([[[AWAY], 7, 'add']]);
    expect(server.get(AWAY)).toMatchObject({ tips: 500, note: 'keep me' });
    expect(shiftsOn(AWAY)).toEqual([3, 7]);
    expect(placed).toEqual({ added: 1, already: 0, failed: 0 });
  });

  it('goes by what the server has, not by what the store holds', async () => {
    const next = shiftDays(SHOWN, 1);

    // Behind both ways: the store shows the shift on a day that lost it, and
    // misses it on a day that has it.
    server.set(SHOWN, day(SHOWN, []));
    server.set(next, day(next, [7]));
    useCalendar.setState({ days: new Map([[SHOWN, day(SHOWN, [7])], [next, day(next, [])]]) });

    const placed = await placeShifts(on(7, SHOWN, next));

    expect(api.saveDay).not.toHaveBeenCalled();
    expect(api.bulk.mock.calls).toEqual([[[SHOWN], 7, 'add']]);
    expect(placed).toEqual({ added: 1, already: 1, failed: 0 });
  });

  it('takes nothing off when the first date already has the shift', async () => {
    const [second, third] = [shiftDays(SHOWN, 1), shiftDays(SHOWN, 2)];
    const clocked = { ...day(SHOWN, []), shifts: [entry(7, { actual_start: '09:10', actual_end: '17:40' })] } as unknown as CalendarDayData;

    // What the brush reads as «take them all off»: the earliest date of the
    // run carries the shift, and the store knows it.
    server.set(SHOWN, clocked);
    useCalendar.setState({ days: new Map([[SHOWN, clocked]]) });

    const placed = await placeShifts(on(7, SHOWN, second, third), 'Painted shifts');

    expect(api.bulk.mock.calls).toEqual([[[second, third], 7, 'add']]);
    expect(server.get(SHOWN)?.shifts[0]).toMatchObject({ actual_start: '09:10', actual_end: '17:40' });
    expect(shiftsOn(second)).toEqual([7]);
    expect(shiftsOn(third)).toEqual([7]);
    expect(placed).toEqual({ added: 2, already: 1, failed: 0 });
  });

  it('changes nothing the second time round, and says so', async () => {
    const entries = [...on(7, SHOWN, AWAY), ...on(8, AWAY)];

    server.set(AWAY, day(AWAY, [3], { tips: 500 }));

    expect(await placeShifts(entries)).toEqual({ added: 3, already: 0, failed: 0 });

    const after = JSON.stringify([...server]);

    api.bulk.mockClear();

    expect(await placeShifts(entries)).toEqual({ added: 0, already: 3, failed: 0 });
    expect(api.bulk).not.toHaveBeenCalled();
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(JSON.stringify([...server])).toBe(after);
  });

  it('puts a shift named twice for one date on once, and counts the other as there', async () => {
    const placed = await placeShifts(on(7, AWAY, AWAY));

    expect(api.bulk.mock.calls).toEqual([[[AWAY], 7, 'add']]);
    expect(placed).toEqual({ added: 1, already: 1, failed: 0 });
  });

  it('without a network, puts the shifts on the days the page holds through the offline queue, and on no day it never loaded', async () => {
    const gone = () => Promise.reject(new TypeError('Failed to fetch'));

    server.set(SHOWN, day(SHOWN, [3], { tips: 500, version: 4 }));
    useCalendar.setState({ days: new Map([[SHOWN, server.get(SHOWN) as CalendarDayData]]), templates: [template(7)] });
    vi.stubGlobal('navigator', { onLine: false });
    api.days.mockImplementation(gone);
    api.bulk.mockImplementation(gone);
    api.saveDay.mockImplementation(gone);

    const placed = await placeShifts(on(7, SHOWN, AWAY));

    // The day on screen waits whole, on the version it showed, to be replayed
    // over whatever the server has by the time it goes; nothing is guessed
    // for a day the page never loaded.
    expect(placed).toEqual({ added: 1, already: 0, failed: 1 });
    expect(queue.put).toHaveBeenCalledTimes(1);
    expect(queue.put.mock.calls[0][0]).toMatchObject({ date: SHOWN, body: { version: 4, tips: 500 } });
    expect(queue.put.mock.calls[0][0].body.shifts.map((item) => item.shift_id)).toEqual([3, 7]);
    expect(useCalendar.getState().days.get(SHOWN)?.shifts.map((item) => item.shift_id)).toEqual([3, 7]);
    expect(shiftsOn(SHOWN)).toEqual([3]);
    expect(useCalendar.getState().error).not.toBeNull();
    expect(useCalendar.getState().undoStack.at(-1)?.actions).toEqual([
      expect.objectContaining({ kind: 'stroke', templateId: 7, dates: [SHOWN], mode: 'remove' }),
    ]);
  });

  it('writes nothing where the days cannot be read', async () => {
    api.days.mockRejectedValueOnce(new HttpError(500, 'Internal server error.'));

    const placed = await placeShifts(on(7, SHOWN, AWAY));

    // No read, no telling what is there: a guess is what used to cost a day.
    expect(api.bulk).not.toHaveBeenCalled();
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(placed).toEqual({ added: 0, already: 0, failed: 2 });
    expect(useCalendar.getState().error).not.toBeNull();
    expect(useCalendar.getState().saving).toBe(false);
    expect(useCalendar.getState().undoStack).toHaveLength(0);
  });

  it('counts what a refusal cost and carries on with the rest', async () => {
    api.bulk.mockRejectedValueOnce(new HttpError(404, 'Shift does not exist.'));

    const placed = await placeShifts([...on(8, AWAY), ...on(7, AWAY, SHOWN)]);

    expect(shiftsOn(AWAY)).toEqual([7]);
    expect(shiftsOn(SHOWN)).toEqual([7]);
    expect(placed).toEqual({ added: 2, already: 0, failed: 1 });
    expect(useCalendar.getState().error).toBe('Shift does not exist.');
    expect(useCalendar.getState().saving).toBe(false);
  });

  it('sends a long run in strokes the server will take', async () => {
    const dates = Array.from({ length: 450 }, (_, index) => shiftDays('2026-01-01', index));

    const placed = await placeShifts(on(7, ...dates));

    expect(api.bulk.mock.calls.map(([sent]) => sent.length)).toEqual([400, 50]);
    expect(placed).toEqual({ added: 450, already: 0, failed: 0 });
  });

  it('shows the shift on a day it holds, on the version the stroke left it on', async () => {
    server.set(SHOWN, day(SHOWN, [], { version: 4, tips: 100 }));
    useCalendar.setState({
      templates: [template(7)],
      days: new Map([[SHOWN, day(SHOWN, [], { version: 4, tips: 100 })]]),
    });
    holdReloads();

    await placeShifts(on(7, SHOWN));

    // A tip typed before the read lands goes out as the page holds the day. On
    // the old version it would be refused over this person's own import; on
    // the new one without the shift it would take the shift off again.
    const held = useCalendar.getState().days.get(SHOWN);

    expect(held).toMatchObject({ version: 5, tips: 100 });
    expect(held?.shifts.map((item) => item.shift_id)).toEqual([7]);
  });

  it('shows a day of the grid that had nothing on it', async () => {
    useCalendar.setState({ templates: [template(7)] });
    holdReloads();

    await placeShifts(on(7, SHOWN, AWAY));

    const days = useCalendar.getState().days;

    expect(days.get(SHOWN)).toMatchObject({ version: 1 });
    expect(days.get(SHOWN)?.shifts.map((item) => item.shift_id)).toEqual([7]);
    // Outside the grid nothing is made up: what else is on that day was never read.
    expect(days.has(AWAY)).toBe(false);
  });

  it('leaves a held day on its old version where it cannot show the shift', async () => {
    server.set(SHOWN, day(SHOWN, [], { version: 4 }));
    useCalendar.setState({ days: new Map([[SHOWN, day(SHOWN, [], { version: 4 })]]) });
    holdReloads();

    await placeShifts(on(7, SHOWN));

    // The page knows no template 7. On the new version this day, saved whole,
    // would go through without the shift; on the old one it is refused.
    expect(useCalendar.getState().days.get(SHOWN)).toMatchObject({ version: 4, shifts: [] });
  });

  it('takes in what somebody else wrote to the day along with the shift', async () => {
    // Another device has been at the day since the page read it.
    server.set(SHOWN, day(SHOWN, [3], { version: 6, tips: 900 }));
    useCalendar.setState({
      templates: [template(7)],
      days: new Map([[SHOWN, day(SHOWN, [], { version: 4, tips: 100 })]]),
    });
    holdReloads();

    await placeShifts(on(7, SHOWN));

    // Built on the day as it was read for this run, not on the stale copy: the
    // new version over the old tips would let a save through that buries theirs.
    const held = useCalendar.getState().days.get(SHOWN);

    expect(held).toMatchObject({ version: 7, tips: 900 });
    expect(held?.shifts.map((item) => item.shift_id)).toEqual([3, 7]);
  });

  it('shows two templates landing on one day, each on the other', async () => {
    server.set(SHOWN, day(SHOWN, [], { version: 4 }));
    useCalendar.setState({ templates: [template(7), template(8)], days: new Map([[SHOWN, day(SHOWN, [], { version: 4 })]]) });
    holdReloads();

    await placeShifts([...on(7, SHOWN), ...on(8, SHOWN)]);

    const held = useCalendar.getState().days.get(SHOWN);

    expect(held?.version).toBe(6);
    expect(held?.shifts.map((item) => item.shift_id)).toEqual([7, 8]);
  });

  it('puts the shift on a day with an edit still waiting for the network on top of that edit, as a save of the day', async () => {
    server.set(SHOWN, day(SHOWN, [], { version: 4 }));
    useCalendar.setState({
      templates: [template(7)],
      days: new Map([[SHOWN, day(SHOWN, [], { version: 4, queued_at: 1, tips: 250 })]]),
    });
    api.saveDay.mockImplementation(async (date, request) => {
      const saved = { ...day(date, []), ...request, version: (request.version ?? 0) + 1 } as unknown as CalendarDayData;

      server.set(date, saved);

      return saved;
    });
    holdReloads();

    expect(await placeShifts(on(7, SHOWN))).toEqual({ added: 1, already: 0, failed: 0 });

    // Not the server's stroke under the copy, which the copy would then take
    // off again: the day goes whole, the copy's edit and the shift together.
    expect(api.bulk).not.toHaveBeenCalled();
    expect(api.saveDay).toHaveBeenCalledTimes(1);
    expect(api.saveDay.mock.calls[0][1]).toMatchObject({ version: 4, tips: 250 });
    expect(api.saveDay.mock.calls[0][1].shifts.map((item) => item.shift_id)).toEqual([7]);
    expect(useCalendar.getState().days.get(SHOWN)?.shifts.map((item) => item.shift_id)).toEqual([7]);
  });

  it('undoes by taking off what it put on, and nothing else', async () => {
    const beside = shiftDays(AWAY, 1);

    server.set(SHOWN, day(SHOWN, [7]));
    server.set(AWAY, day(AWAY, [3], { tips: 500, note: 'keep me' }));

    useCalendar.setState({ templates: [template(7)] });

    await placeShifts(on(7, SHOWN, AWAY, beside));
    api.bulk.mockClear();

    await undo();

    // The days outside the grid were never in the store. Put back from there
    // they would go back blank; taken off by the same stroke they keep the rest.
    expect(api.saveDay).not.toHaveBeenCalled();
    expect(api.bulk.mock.calls).toEqual([[[AWAY, beside], 7, 'remove']]);
    expect(shiftsOn(SHOWN)).toEqual([7]);
    expect(shiftsOn(AWAY)).toEqual([3]);
    expect(server.get(AWAY)).toMatchObject({ tips: 500, note: 'keep me' });

    api.bulk.mockClear();

    await redo();

    expect(api.saveDay).not.toHaveBeenCalled();
    expect(api.bulk.mock.calls).toEqual([[[AWAY, beside], 7, 'add']]);
    expect(shiftsOn(AWAY)).toEqual([3, 7]);
  });

  it('shows an undone shift gone from a day it holds, and leaves a day somebody else moved', async () => {
    const next = shiftDays(SHOWN, 1);

    useCalendar.setState({ templates: [template(7)] });

    await placeShifts(on(7, SHOWN, next));
    // The page holds both days as the stroke left them, on the version it moved them to.
    expect(useCalendar.getState().days.get(next)?.version).toBe(1);

    // Another device writes to the second day before the undo.
    server.set(next, { ...(server.get(next) as CalendarDayData), version: 5, tips: 900 });
    holdReloads();

    await undo();

    const days = useCalendar.getState().days;

    expect(days.get(SHOWN)).toMatchObject({ version: 2, shifts: [] });
    // Left on the version the page had: what the other device wrote is not
    // known here, and a save from this copy has to be refused, not let through.
    expect(days.get(next)?.version).toBe(1);
  });

  it('leaves no step to undo when nothing was added', async () => {
    server.set(AWAY, day(AWAY, [7]));

    await placeShifts(on(7, AWAY));

    expect(useCalendar.getState().undoStack).toHaveLength(0);
  });

  it('reads the grid again after a stroke whose answer was lost', async () => {
    const stroke = api.bulk.getMockImplementation() as typeof calendarApi.bulk;

    // The stroke lands, and the line drops before its answer is back.
    api.bulk.mockImplementationOnce(async (...sent) => {
      await stroke(...sent);

      throw new TypeError('Failed to fetch');
    });

    expect(await placeShifts(on(7, SHOWN))).toEqual({ added: 0, already: 0, failed: 1 });
    expect(shiftsOn(SHOWN)).toEqual([7]);

    // The next run will find the shift there and add nothing, so this is the
    // read that puts it on the page.
    await vi.waitFor(() =>
      expect(useCalendar.getState().days.get(SHOWN)?.shifts.map((item) => item.shift_id)).toEqual([7]),
    );
    expect(await placeShifts(on(7, SHOWN))).toEqual({ added: 0, already: 1, failed: 0 });
  });

  it('waits for a save already on its way before it reads the days', async () => {
    const before = day(SHOWN, [], { version: 4 });

    server.set(SHOWN, before);
    useCalendar.setState({ templates: [template(7)], days: new Map([[SHOWN, before]]) });

    const order: string[] = [];
    let land = (): void => {};

    api.saveDay.mockImplementation(
      (date) =>
        new Promise((resolve) => {
          land = () => {
            const saved = day(date, [], { version: 5, tips: 100 });

            server.set(date, saved);
            order.push('saved');
            resolve(saved);
          };
        }),
    );
    api.days.mockImplementation(async (from, to, options) => {
      if (options?.fresh === true) order.push('read');

      return read(from, to);
    });

    // A tip typed a moment before the import, still on its way out on version 4.
    void saveDay(SHOWN, { ...toSavePayload(before), tips: 100 });

    const placing = placeShifts(on(7, SHOWN));

    // As far as the placement gets on its own while the save is out.
    await new Promise((resolve) => setTimeout(resolve, 0));

    const early = [...order];

    land();

    // The other way round the stroke moves the day first, and the save comes
    // back refused over this person's own import.
    expect(await placing).toEqual({ added: 1, already: 0, failed: 0 });
    expect(early).toEqual([]);
    // The placement's read comes after the save. The save may then read the
    // days once more for its own wage shares; that one is not the placement's.
    expect(order.slice(0, 2)).toEqual(['saved', 'read']);
    expect(server.get(SHOWN)).toMatchObject({ version: 6, tips: 100 });
    expect(shiftsOn(SHOWN)).toEqual([7]);
  });

  it('leaves a day alone on the page while a save for it is out', async () => {
    const before = day(SHOWN, [], { version: 4 });
    const typed = day(SHOWN, [], { version: 4, tips: 100 });

    server.set(SHOWN, before);
    useCalendar.setState({ templates: [template(7)], days: new Map([[SHOWN, before]]) });
    holdReloads();

    let land = (): void => {};

    api.saveDay.mockImplementation(
      () =>
        new Promise((resolve) => {
          land = () => resolve(server.get(SHOWN) as CalendarDayData);
        }),
    );

    const stroke = api.bulk.getMockImplementation() as typeof calendarApi.bulk;

    // A tip typed while the stroke is in the air: the page shows it, and its
    // save has not come back.
    api.bulk.mockImplementationOnce(async (...sent) => {
      useCalendar.setState({ days: new Map([[SHOWN, typed]]) });
      void saveDay(SHOWN, toSavePayload(typed));

      return stroke(...sent);
    });

    await placeShifts(on(7, SHOWN));

    const shown = useCalendar.getState().days.get(SHOWN);

    // The save is let home before anything is judged, so the lane is not left open behind this test.
    land();
    await daySettled(SHOWN);

    // The day as the stroke left it has no tip on it. Put on the page then, it
    // would have taken what was typed off the screen before its save had an answer.
    expect(shown).toMatchObject({ version: 4, tips: 100, shifts: [] });
  });
});

describe('placing a calendar file', () => {
  const dentist = { name: 'Dentist', date: AWAY, start: '18:00', end: '19:00' };

  it('makes an event once, however many times the file comes in', async () => {
    const first = await placeOnCalendar([], [dentist]);
    const second = await placeOnCalendar([], [dentist]);

    expect(api.createEvent).toHaveBeenCalledTimes(1);
    expect(events).toHaveLength(1);
    expect(first.events).toEqual({ added: 1, already: 0, failed: 0 });
    expect(second.events).toEqual({ added: 0, already: 1, failed: 0 });
  });

  it('knows an event by its day, its name and its hours', async () => {
    await placeOnCalendar([], [dentist]);

    const placed = await placeOnCalendar(
      [],
      [
        // The name as the server keeps it: without the spaces round it.
        { ...dentist, name: ' Dentist ' },
        { ...dentist, start: '09:00', end: '10:00' },
        { ...dentist, date: shiftDays(AWAY, 1) },
        { ...dentist, name: 'Dentist again' },
        { ...dentist, start: null, end: null },
      ],
    );

    expect(placed.events).toEqual({ added: 4, already: 1, failed: 0 });
    expect(events).toHaveLength(5);
  });

  it('does not take a week of leave under the same name for the one evening', async () => {
    events.push({
      id: 40,
      name: 'Dentist',
      start_date: shiftDays(AWAY, -2),
      end_date: shiftDays(AWAY, 2),
      start_time: '18:00',
      end_time: '19:00',
    } as unknown as CalendarEvent);

    const placed = await placeOnCalendar([], [dentist]);

    expect(placed.events).toEqual({ added: 1, already: 0, failed: 0 });
  });

  it('makes an event the file names twice once', async () => {
    const placed = await placeOnCalendar([], [dentist, dentist]);

    expect(api.createEvent).toHaveBeenCalledTimes(1);
    expect(placed.events).toEqual({ added: 1, already: 1, failed: 0 });
  });

  it('counts an event the server refused and goes on to the next', async () => {
    api.createEvent.mockRejectedValueOnce(new HttpError(400, 'Name must be at most 80 characters.'));

    const placed = await placeOnCalendar([], [{ ...dentist, name: 'x'.repeat(90) }, dentist]);

    expect(placed.events).toEqual({ added: 1, already: 0, failed: 1 });
    expect(useCalendar.getState().error).toBe('Name must be at most 80 characters.');
  });

  it('reads once for the shifts and the events of a file, across all its dates', async () => {
    const later = shiftDays(SHOWN, 3);

    server.set(SHOWN, day(SHOWN, [7]));

    const placed = await placeOnCalendar(on(7, SHOWN, later), [dentist]);

    const fresh = api.days.mock.calls.filter(([, , options]) => options?.fresh === true);

    expect(fresh).toEqual([[AWAY, later, { fresh: true }]]);
    expect(placed).toEqual({
      shifts: { added: 1, already: 1, failed: 0 },
      events: { added: 1, already: 0, failed: 0 },
    });
  });

  it('makes no event where the days cannot be read', async () => {
    api.days.mockRejectedValueOnce(new TypeError('Failed to fetch'));

    const placed = await placeOnCalendar(on(7, SHOWN), [dentist]);

    expect(api.createEvent).not.toHaveBeenCalled();
    expect(api.bulk).not.toHaveBeenCalled();
    expect(placed).toEqual({
      shifts: { added: 0, already: 0, failed: 1 },
      events: { added: 0, already: 0, failed: 1 },
    });
  });
});
