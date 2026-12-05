import { beforeEach, describe, expect, it } from 'vitest';

import { addCashTip } from '@/lib/cash-tip';
import type { CalendarDayData, DaySave } from '@/lib/types';

/*
 * Cash put on the card after a shift, written into that day's tips from the
 * bank screen. The screen holds the month as it was when it opened; another
 * device may have changed the day since, and what it wrote stays.
 */

let held: CalendarDayData | undefined;
let asked: { method: string; path: string; body?: unknown }[];
/** Run once just before a write reaches the server: another device getting there first. */
let meanwhile: (() => void) | null;

const day = (over: Record<string, unknown> = {}) =>
  ({
    date: '2026-11-20',
    version: 3,
    shifts: [{ shift_id: 7, worked: false, needs_cover: false, actual_start: null, actual_end: null, break_minutes: null, revenue: null }],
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
  const method = options.method ?? 'GET';

  asked.push({ method, path, body: options.body });

  if (method === 'GET') return { days: held === undefined ? [] : [held] } as T;

  meanwhile?.();
  meanwhile = null;

  const body = options.body as DaySave;

  // The server's own rule: a day that moved since it was read is not overwritten.
  if ((held?.version ?? 0) !== body.version) throw Object.assign(new Error('stale'), { status: 409 });

  held = { ...day(), ...body, version: (held?.version ?? 0) + 1 } as unknown as CalendarDayData;

  return held as T;
};

beforeEach(() => {
  held = day();
  asked = [];
  meanwhile = null;
});

describe('cash tips from the statement', () => {
  it('reads the day afresh and writes it on the version it read', async () => {
    await addCashTip(call, '2026-11-20', 350);

    expect(asked.map((request) => `${request.method} ${request.path}`)).toEqual([
      'GET /shifter/v1/days?from=2026-11-20&to=2026-11-20',
      'PUT /shifter/v1/days/2026-11-20',
    ]);
    expect((asked[1].body as DaySave).version).toBe(3);
    // The tips are the evening's whole and the cash a part of it: on a day
    // with none written down, cash alone was cut to nothing by the server.
    expect(held).toMatchObject({ tips: 350, tips_cash: 350, version: 4 });
  });

  it('adds to what was written by hand rather than replacing it', async () => {
    held = day({ tips: 500, tips_cash: 200, note: 'кухня' });

    await addCashTip(call, '2026-11-20', 300.1);

    expect(held).toMatchObject({ tips: 800.1, tips_cash: 500.1, note: 'кухня' });
  });

  it('does not write over an edit made on another device, and goes again on it', async () => {
    // Between the read and the write the day was ticked as worked and given
    // a note elsewhere. The stale write is refused; the second one is built on
    // the edit and keeps it.
    meanwhile = () => {
      held = day({
        version: 4,
        note: 'с другого телефона',
        shifts: [{ shift_id: 7, worked: true, needs_cover: false, actual_start: '18:00', actual_end: '23:00', break_minutes: null, revenue: null }],
      });
    };

    await addCashTip(call, '2026-11-20', 120);

    expect(asked.filter((request) => request.method === 'PUT')).toHaveLength(2);
    expect(held).toMatchObject({ note: 'с другого телефона', tips: 120, tips_cash: 120, version: 5 });
    expect(held?.shifts[0]).toMatchObject({ worked: true, actual_start: '18:00' });
  });

  it('gives up after one more try, and says so', async () => {
    let moves = 0;
    const busy = async <T>(path: string, options: { method?: string; body?: unknown } = {}): Promise<T> => {
      if (options.method === 'PUT') {
        moves += 1;
        held = day({ version: (held?.version ?? 0) + 1 });
      }

      return call<T>(path, options);
    };

    await expect(addCashTip(busy, '2026-11-20', 50)).rejects.toMatchObject({ status: 409 });
    expect(moves).toBe(2);
  });

  it('starts a day that is not there yet', async () => {
    held = undefined;

    await addCashTip(call, '2026-11-20', 80);

    expect(held).toMatchObject({ tips: 80, tips_cash: 80, version: 1 });
  });
});
