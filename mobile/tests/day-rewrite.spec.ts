import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { beforeEach, describe, expect, it, vi } from 'vitest';

const server = vi.hoisted(() => ({ calls: [] as { path: string; method?: string; body?: unknown }[] }));
const answers = vi.hoisted(() => ({ reply: (() => undefined) as (path: string, options?: { method?: string; body?: unknown }) => unknown }));

vi.mock('@/lib/api', () => ({
  getSession: () => null,
  ApiError: class extends Error {
    constructor(public status: number) {
      super(`HTTP ${status}`);
    }
  },
  api: async (path: string, options?: { method?: string; body?: unknown }) => {
    server.calls.push({ path, method: options?.method, body: options?.body });

    return answers.reply(path, options);
  },
}));

const { ApiError } = await import('@/lib/api');
const { addShiftToDay } = await import('@/lib/day-rewrite');

import { CalendarDayData, DaySave, DayShiftEntry } from '@/lib/types';

/** What a gig taken on the board turns into: a template of its own, here without the clock. */
const template = { id: 9, start_time: '10:00', end_time: '18:00', week_hours: [], auto_clock: false };

const held = (shift_id: number): DayShiftEntry =>
  ({
    shift_id,
    name: 'Обед',
    symbol: null,
    colour: null,
    start_time: '10:00',
    end_time: '16:00',
    hours: 6,
    worked: false,
    needs_cover: false,
    actual_start: null,
    actual_end: null,
    break_minutes: null,
    earned: 0,
    revenue: null,
    guests: null,
    zone: 'unset',
    revenue_percent: null,
    auto_closed: false,
  }) as DayShiftEntry;

const day = (date: string, shifts: DayShiftEntry[], version: number, tips = 0): CalendarDayData =>
  ({
    date,
    shifts,
    sales: [],
    tips,
    tips_cash: null,
    tip_pool: null,
    deductions: 0,
    note: null,
    colour: null,
    hours: 0,
    earned: 0,
    planned: 0,
    version,
  }) as CalendarDayData;

/** The day as the server holds it on each read, and the refusals the next PUTs meet. */
function stands(...days: CalendarDayData[]) {
  let reads = 0;
  const refusals: unknown[] = [];

  answers.reply = (_path, options) => {
    if (options?.method === 'PUT') {
      const refused = refusals.shift();

      if (refused !== undefined) throw refused;

      return days[days.length - 1];
    }

    const read = days[Math.min(reads, days.length - 1)];

    reads += 1;

    return { days: read === undefined ? [] : [read] };
  };

  return { refuseNext: (why: unknown) => refusals.push(why) };
}

const puts = () => server.calls.filter((call) => call.method === 'PUT').map((call) => call.body as DaySave);

const now = new Date('2026-11-10T12:00:00');

beforeEach(() => {
  server.calls.length = 0;
});

describe('a gig put on the calendar', () => {
  it('reads the day again on a 409 and keeps what was written there meanwhile', async () => {
    const { refuseNext } = stands(
      day('2026-11-20', [held(4)], 3),
      day('2026-11-20', [held(4)], 4, 300),
    );

    refuseNext(new ApiError(409, 'HTTP 409'));

    await expect(addShiftToDay(template, '2026-11-20', now)).resolves.toBe(true);

    expect(puts()).toHaveLength(2);
    expect(puts()[1].version).toBe(4);
    expect(puts()[1].tips).toBe(300);
    expect(puts()[1].shifts.map((entry) => entry.shift_id)).toEqual([4, 9]);
  });

  it('gives up after the second refusal', async () => {
    const { refuseNext } = stands(day('2026-11-20', [], 3));

    refuseNext(new ApiError(409, 'HTTP 409'));
    refuseNext(new ApiError(409, 'HTTP 409'));

    await expect(addShiftToDay(template, '2026-11-20', now)).rejects.toBeInstanceOf(ApiError);
    expect(puts()).toHaveLength(2);
  });

  it('counts a day already gone by as worked, as the brush does', async () => {
    stands(day('2026-11-05', [], 1));

    await addShiftToDay(template, '2026-11-05', now);

    expect(puts()[0].shifts[0]).toMatchObject({ shift_id: 9, worked: true });
  });

  it('leaves a day ahead as a plan', async () => {
    stands(day('2026-11-20', [], 1));

    await addShiftToDay(template, '2026-11-20', now);

    expect(puts()[0].shifts[0]).toMatchObject({ shift_id: 9, worked: false });
  });

  it('keeps a shift on the clock planned until it is over, the day it is struck', async () => {
    stands(day('2026-11-10', [], 1));

    await addShiftToDay({ ...template, auto_clock: true }, '2026-11-10', now);

    expect(puts()[0].shifts[0].worked).toBe(false);
  });
});

describe('the board\'s «В календарь»', () => {
  it('writes the day through the shared path rather than a PUT of its own', () => {
    const screen = readFileSync(join(__dirname, '..', 'src', 'app', '(tabs)', 'gigs.tsx'), 'utf8');

    expect(screen).toContain('addShiftToDay(template, gig.date)');
    expect(screen).not.toMatch(/\/shifter\/v1\/days\//);
  });
});
