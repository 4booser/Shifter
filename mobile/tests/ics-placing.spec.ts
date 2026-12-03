import { beforeEach, describe, expect, it } from 'vitest';

import { placeIcs } from '@/lib/ics-placing';
import type { CalendarDayData, CalendarEvent, DaySave } from '@/lib/types';

/*
 * A calendar file comes in more than once: the rota changed, so the export is
 * taken again and brought in again. The second time has to be a no-op for what
 * is already there, and what the screen says afterwards has to be what
 * happened. The server here is two lists, and every answer is read from them.
 */

let days: Map<string, CalendarDayData>;
let events: CalendarEvent[];
/** Every request made, in order. */
let asked: { method: string; path: string; body?: unknown }[];
/** Requests to refuse, by a test's choosing. */
let refuse: (method: string, path: string) => number | null;

const day = (date: string, over: Record<string, unknown> = {}) =>
  ({
    date,
    version: 1,
    shifts: [],
    sales: [],
    tips: null,
    tips_cash: null,
    tip_pool: null,
    deductions: 0,
    note: null,
    colour: null,
    ...over,
  }) as unknown as CalendarDayData;

const call = async <T>(path: string, options: { method?: string; body?: unknown } = {}): Promise<T> => {
  const method = options.method ?? (options.body !== undefined ? 'POST' : 'GET');

  asked.push({ method, path, body: options.body });

  const status = refuse(method, path);

  if (status !== null) throw Object.assign(new Error('refused'), { status });

  if (method === 'GET') {
    const [, from, to] = /from=([\d-]+)&to=([\d-]+)/.exec(path) as RegExpExecArray;

    return {
      days: [...days.values()].filter((item) => item.date >= from && item.date <= to),
      events: events.filter((item) => item.start_date <= to && item.end_date >= from),
    } as T;
  }

  if (method === 'PUT') {
    const date = path.slice(-10);
    const body = options.body as DaySave;
    const held = days.get(date);

    // The server's own rule: a day that moved since it was read is not overwritten.
    if (held !== undefined && body.version !== held.version) throw Object.assign(new Error('stale'), { status: 409 });

    days.set(date, { ...day(date), ...body, version: (held?.version ?? 0) + 1 } as unknown as CalendarDayData);

    return days.get(date) as T;
  }

  const made = { ...(options.body as object), id: events.length + 1 } as unknown as CalendarEvent;

  events.push(made);

  return made as T;
};

const made = (method: string) => asked.filter((request) => request.method === method);

const shiftsOn = (date: string) => days.get(date)?.shifts.map((entry) => entry.shift_id);

beforeEach(() => {
  days = new Map();
  events = [];
  asked = [];
  refuse = () => null;
});

describe('a calendar file on the phone', () => {
  const rota = [
    { date: '2026-09-01', templateId: 7 },
    { date: '2026-09-02', templateId: 7 },
  ];
  const dentist = { name: 'Dentist', date: '2026-09-02', start: '18:00', end: '19:00' };

  it('changes nothing the second time it comes in, and says so', async () => {
    const first = await placeIcs(call, rota, [dentist]);

    expect(first).toEqual({
      shifts: { added: 2, already: 0, failed: 0 },
      events: { added: 1, already: 0, failed: 0 },
    });

    const after = JSON.stringify([[...days], events]);

    asked = [];

    const second = await placeIcs(call, rota, [dentist]);

    expect(second).toEqual({
      shifts: { added: 0, already: 2, failed: 0 },
      events: { added: 0, already: 1, failed: 0 },
    });
    // Looked once, and wrote nothing: no second dentist, no day saved again.
    expect(made('GET')).toHaveLength(1);
    expect(made('PUT')).toHaveLength(0);
    expect(made('POST')).toHaveLength(0);
    expect(JSON.stringify([[...days], events])).toBe(after);
  });

  it('asks what stands once, however long the rota', async () => {
    // A read per shift is what ran a year's rota into the server's limit, and
    // the second time round turned shifts that were there into failures.
    const year = Array.from({ length: 200 }, (_, index) => ({
      date: new Date(Date.UTC(2026, 0, 1 + index)).toISOString().slice(0, 10),
      templateId: 7,
    }));

    expect((await placeIcs(call, year, [dentist])).shifts).toEqual({ added: 200, already: 0, failed: 0 });
    expect(made('GET').map((request) => request.path)).toEqual(['/shifter/v1/days?from=2026-01-01&to=2026-09-02']);

    asked = [];

    expect((await placeIcs(call, year, [dentist])).shifts).toEqual({ added: 0, already: 200, failed: 0 });
    expect(asked).toHaveLength(1);
  });

  it('adds beside what the day holds, on the version it read', async () => {
    days.set(
      '2026-09-01',
      day('2026-09-01', {
        version: 4,
        tips: 500,
        note: 'keep me',
        shifts: [{ shift_id: 3, worked: true, needs_cover: false, actual_start: '18:00', actual_end: '02:30', break_minutes: 30, revenue: 12000, guests: 40, zone: 'bar' }],
      }),
    );

    await placeIcs(call, [rota[0]], []);

    const sent = made('PUT')[0].body as DaySave;

    expect(sent.version).toBe(4);
    expect(sent).toMatchObject({ tips: 500, note: 'keep me' });
    expect(sent.shifts[0]).toMatchObject({ shift_id: 3, actual_start: '18:00', actual_end: '02:30', revenue: 12000, guests: 40, zone: 'bar' });
    expect(sent.shifts[1]).toMatchObject({ shift_id: 7, worked: false });
  });

  it('counts a day the server refused and goes on to the next', async () => {
    refuse = (method, path) => (method === 'PUT' && path.endsWith('2026-09-01') ? 409 : null);

    const placed = await placeIcs(call, rota, [dentist]);

    expect(placed).toEqual({
      shifts: { added: 1, already: 0, failed: 1 },
      events: { added: 1, already: 0, failed: 0 },
    });
    expect(shiftsOn('2026-09-02')).toEqual([7]);
  });

  it('puts a shift the file names twice for one date on once', async () => {
    const placed = await placeIcs(call, [rota[0], rota[0]], []);

    expect(shiftsOn('2026-09-01')).toEqual([7]);
    expect(placed.shifts).toEqual({ added: 1, already: 1, failed: 0 });
  });

  it('puts two shifts of the file on one day, the second on the day the first left', async () => {
    days.set('2026-09-01', day('2026-09-01', { version: 4, tips: 500 }));

    const placed = await placeIcs(call, [rota[0], { date: '2026-09-01', templateId: 8 }], []);

    // The server here refuses a day sent on a version it has moved past, as the real one does.
    expect(placed.shifts).toEqual({ added: 2, already: 0, failed: 0 });
    expect(shiftsOn('2026-09-01')).toEqual([7, 8]);
    expect(days.get('2026-09-01')).toMatchObject({ version: 6, tips: 500 });
  });

  it('knows an event by its day, its name and its hours', async () => {
    await placeIcs(call, [], [dentist]);

    const placed = await placeIcs(call, [], [
      // The name as the server keeps it: without the spaces round it.
      { ...dentist, name: ' Dentist ' },
      { ...dentist, start: '09:00', end: '10:00' },
      { ...dentist, date: '2026-09-03' },
      { ...dentist, start: null, end: null },
      // Named twice in one file.
      { ...dentist, date: '2026-09-03' },
    ]);

    expect(placed.events).toEqual({ added: 3, already: 2, failed: 0 });
    expect(events).toHaveLength(4);
  });

  it('does not take a week of leave under the same name for the one evening', async () => {
    events.push({
      id: 40,
      name: 'Dentist',
      start_date: '2026-08-31',
      end_date: '2026-09-04',
      start_time: '18:00',
      end_time: '19:00',
    } as unknown as CalendarEvent);

    expect((await placeIcs(call, [], [dentist])).events).toEqual({ added: 1, already: 0, failed: 0 });
  });

  it('writes nothing where it cannot see what is there', async () => {
    refuse = (method) => (method === 'GET' ? 503 : null);

    const placed = await placeIcs(call, rota, [dentist]);

    // An event made blind would be made again by the next import that can
    // see, and a shift would go out on a day built from nothing.
    expect(made('PUT')).toHaveLength(0);
    expect(made('POST')).toHaveLength(0);
    expect(placed).toEqual({
      shifts: { added: 0, already: 0, failed: 2 },
      events: { added: 0, already: 0, failed: 1 },
    });
  });

  it('counts an event the server refused and goes on to the next', async () => {
    let first = true;

    refuse = (method) => {
      if (method !== 'POST' || !first) return null;

      first = false;

      return 400;
    };

    const placed = await placeIcs(call, [], [{ ...dentist, name: 'x'.repeat(90) }, dentist]);

    expect(placed.events).toEqual({ added: 1, already: 0, failed: 1 });
  });
});
