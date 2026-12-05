import { beforeEach, describe, expect, it } from 'vitest';

import { placeIcs } from '@/lib/ics-placing';
import type { CalendarDayData, CalendarEvent } from '@/lib/types';

/*
 * A calendar file comes in more than once: the rota changed, so the export is
 * taken again and brought in again. The second time has to be a no-op for what
 * is already there, and what the screen says afterwards has to be what
 * happened. The server here is two lists, and every answer is read from them.
 */

/** The server's today, for the stroke's rule on what counts as worked. */
const TODAY = '2026-09-01';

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

  if (path === '/shifter/v1/days/bulk') {
    const body = options.body as { dates: string[]; shift_id: number; mode: string };

    // The server's own stroke: it adds to the day as the server has it, takes
    // nothing off, and says of each day whether it was what put the shift there.
    return body.dates.map((date) => {
      const held = days.get(date) ?? day(date, { version: 0 });
      const changed = !held.shifts.some((entry) => entry.shift_id === body.shift_id);
      const after = changed
        ? {
            ...held,
            version: (held.version ?? 0) + 1,
            shifts: [...held.shifts, { shift_id: body.shift_id, worked: date <= TODAY }],
          }
        : held;

      days.set(date, after as CalendarDayData);

      return { ...after, changed };
    }) as T;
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
    // Looked once, and wrote nothing: no second dentist, no stroke again.
    expect(made('GET')).toHaveLength(1);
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

  it('writes a whole rota in one stroke, not a request a day', async () => {
    // Two hundred saves of a day each ran into the server's limit on
    // requests halfway through a year's rota.
    const year = Array.from({ length: 450 }, (_, index) => ({
      date: new Date(Date.UTC(2026, 0, 1 + index)).toISOString().slice(0, 10),
      templateId: 7,
    }));

    expect((await placeIcs(call, year, [])).shifts).toEqual({ added: 450, already: 0, failed: 0 });
    // The server takes four hundred dates at a time.
    expect(made('POST').map((request) => (request.body as { dates: string[] }).dates.length)).toEqual([400, 50]);
    expect(made('PUT')).toHaveLength(0);
  });

  it("adds by the server's stroke, which leaves what the day holds where it is", async () => {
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

    // No day goes out whole: nothing this phone read of it can be written back over it.
    expect(made('PUT')).toHaveLength(0);
    expect(made('POST')).toEqual([
      { method: 'POST', path: '/shifter/v1/days/bulk', body: { dates: ['2026-09-01'], shift_id: 7, mode: 'add' } },
    ]);
    expect(days.get('2026-09-01')).toMatchObject({ tips: 500, note: 'keep me', version: 5 });
    expect(shiftsOn('2026-09-01')).toEqual([3, 7]);
  });

  it('leaves alone a day edited elsewhere since it was read', async () => {
    // Read empty, then given the shift on another device before the stroke:
    // the stroke finds it there and says it changed nothing.
    const original = call;

    days.set('2026-09-05', day('2026-09-05'));

    const late = async <T>(path: string, options: { method?: string; body?: unknown } = {}): Promise<T> => {
      if (path === '/shifter/v1/days/bulk') {
        days.set('2026-09-05', day('2026-09-05', { version: 2, tips: 80, shifts: [{ shift_id: 7, worked: false }] }));
      }

      return original<T>(path, options);
    };

    const placed = await placeIcs(late, [{ date: '2026-09-05', templateId: 7 }], []);

    expect(placed.shifts).toEqual({ added: 0, already: 1, failed: 0 });
    expect(days.get('2026-09-05')).toMatchObject({ version: 2, tips: 80 });
  });

  it('counts the dates of a refused stroke and goes on to the next template', async () => {
    // The template was put in the archive meanwhile, and the server will not paint with it.
    refuse = (_, path) =>
      path === '/shifter/v1/days/bulk' && (asked.at(-1)?.body as { shift_id: number }).shift_id === 8 ? 404 : null;

    const placed = await placeIcs(call, [...rota, { date: '2026-09-03', templateId: 8 }], [dentist]);

    expect(placed).toEqual({
      shifts: { added: 2, already: 0, failed: 1 },
      events: { added: 1, already: 0, failed: 0 },
    });
    expect(shiftsOn('2026-09-02')).toEqual([7]);
  });

  it('leaves the rule on a day gone by to the server, which counts it worked', async () => {
    await placeIcs(call, [{ date: '2026-08-20', templateId: 7 }, { date: '2026-09-20', templateId: 7 }], []);

    expect(days.get('2026-08-20')?.shifts[0]).toMatchObject({ shift_id: 7, worked: true });
    expect(days.get('2026-09-20')?.shifts[0]).toMatchObject({ shift_id: 7, worked: false });
  });

  it('puts a shift the file names twice for one date on once', async () => {
    const placed = await placeIcs(call, [rota[0], rota[0]], []);

    expect(shiftsOn('2026-09-01')).toEqual([7]);
    expect(placed.shifts).toEqual({ added: 1, already: 1, failed: 0 });
  });

  it('puts two shifts of the file on one day, the second on the day the first left', async () => {
    days.set('2026-09-01', day('2026-09-01', { version: 4, tips: 500 }));

    const placed = await placeIcs(call, [rota[0], { date: '2026-09-01', templateId: 8 }], []);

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
    // see. The screens say the network is wanted, not that the file is bad.
    expect(made('PUT')).toHaveLength(0);
    expect(made('POST')).toHaveLength(0);
    expect(placed).toEqual({
      shifts: { added: 0, already: 0, failed: 2 },
      events: { added: 0, already: 0, failed: 1 },
      unread: true,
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
