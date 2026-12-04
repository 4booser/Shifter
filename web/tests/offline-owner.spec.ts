import { beforeEach, describe, expect, it, vi } from 'vitest';

import { calendarApi } from '@/lib/api/calendar';
import { HttpError } from '@/lib/api/http';
import { accountOf } from '@/lib/auth/session';
import { CalendarDayData, DaySave, DaysResponse, EMPTY_SUMMARY, toSavePayload } from '@/lib/calendar/models';
import { flushOffline, loadGrid, saveDay, useCalendar } from '@/lib/store/calendar';
import { PendingDay, adopt, offlineQueue, ownedBy } from '@/lib/store/offline';

/*
 * Days saved without a network wait on the device, and a device changes
 * hands. Each day says whose it is: it goes out under that account only, and
 * nobody else's calendar shows it. A day the server will never take stops
 * going out on every page load and waits for its owner to look.
 */

vi.mock('@/lib/api/calendar', () => ({
  calendarApi: { saveDay: vi.fn(), days: vi.fn(), payouts: vi.fn() },
}));

vi.mock('@/lib/store/offline', async (original) => ({
  ...(await original<typeof import('@/lib/store/offline')>()),
  offlineQueue: { all: vi.fn(), put: vi.fn(), remove: vi.fn() },
}));

const api = vi.mocked(calendarApi);
const queue = vi.mocked(offlineQueue);

const DATE = '2026-11-16';

/** An access token as the server writes it, as far as anything here reads one. */
const tokenFor = (id: number) =>
  `x.${btoa(JSON.stringify({ 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier': String(id) }))
    .replace(/\+/g, '-')
    .replace(/\//g, '_')
    .replace(/=+$/, '')}.y`;

const day = (over: Partial<CalendarDayData> = {}) =>
  ({
    date: DATE,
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

const held = (over: Partial<PendingDay> = {}): PendingDay => ({
  date: DATE,
  body: { ...toSavePayload(day()), deductions: 777 } as DaySave,
  queuedAt: 1_000,
  base: toSavePayload(day()),
  owner: '1',
  ...over,
});

const read = (): DaysResponse => ({ ...EMPTY_SUMMARY, days: [day()], events: [] });

beforeEach(() => {
  vi.clearAllMocks();
  vi.stubGlobal('navigator', { onLine: true });
  vi.stubGlobal('location', { origin: 'http://localhost', pathname: '/dashboard', assign: vi.fn() });

  api.days.mockImplementation(async () => read());
  api.payouts.mockResolvedValue([]);
  queue.put.mockResolvedValue(true);
  queue.remove.mockResolvedValue();
  queue.all.mockResolvedValue([]);

  useCalendar.setState({
    month: { year: 2026, month: 11 },
    days: new Map([[DATE, day()]]),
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

describe('whose a waiting day is', () => {
  it('is read from the access token the server wrote', () => {
    expect(accountOf(tokenFor(42))).toBe('42');
    expect(accountOf('not a token')).toBeNull();
    expect(accountOf(null)).toBeNull();
  });

  it('shows each account only its own days', () => {
    const mine = held({ owner: '1' });
    const theirs = held({ owner: '2', date: '2026-11-17' });

    expect(ownedBy([mine, theirs], '1')).toEqual([mine]);
    expect(ownedBy([mine, theirs], '2')).toEqual([theirs]);
    expect(ownedBy([mine, theirs], null)).toEqual([]);
  });

  it('gives days kept before owners to whoever is signed in, and to nobody when nobody is', () => {
    const { owner: _owner, ...old } = held();

    expect(adopt([old], '7')).toEqual([{ ...old, owner: '7' }]);
    expect(ownedBy(adopt([old], null), '7')).toEqual([]);
  });
});

describe('a waiting day the server turns down for good', () => {
  it('is kept and marked, not sent again on its own, and sent again when asked', async () => {
    let waiting = [held()];

    queue.all.mockImplementation(async () => waiting);
    queue.put.mockImplementation(async (entry) => {
      waiting = [entry];

      return true;
    });
    api.saveDay.mockRejectedValue(new HttpError(404, 'Some shifts do not exist.'));

    await flushOffline();

    expect(api.saveDay).toHaveBeenCalledTimes(1);
    expect(waiting).toEqual([expect.objectContaining({ dead: true, owner: '1' })]);
    expect(queue.remove).not.toHaveBeenCalled();
    expect(useCalendar.getState().pendingOffline).toBe(1);
    expect(useCalendar.getState().dayStatus.get(DATE)).toBe('failed');

    // The next page load, and the one after.
    await flushOffline();
    await flushOffline();

    expect(api.saveDay).toHaveBeenCalledTimes(1);

    // Its owner presses retry.
    api.saveDay.mockResolvedValueOnce(day({ version: 2, deductions: 777 }));
    queue.remove.mockImplementation(async () => {
      waiting = [];
    });

    await flushOffline({ byHand: true });

    expect(api.saveDay).toHaveBeenCalledTimes(2);
    expect(waiting).toEqual([]);
  });

  it('is only a day turned down outright: a server that fell over leaves it to go again', async () => {
    let waiting = [held()];

    queue.all.mockImplementation(async () => waiting);
    queue.put.mockImplementation(async (entry) => {
      waiting = [entry];

      return true;
    });
    api.saveDay.mockRejectedValue(new HttpError(500, 'Broken.'));

    await flushOffline();
    await flushOffline();

    expect(api.saveDay).toHaveBeenCalledTimes(2);
    expect(waiting[0].dead).toBeUndefined();
  });
});

describe('a day turned down for good, and the calendar', () => {
  it('shows the day as the server has it, and lets it go once a save of the same day lands', async () => {
    queue.all.mockResolvedValue([held({ dead: true })]);
    useCalendar.setState({ pendingOffline: 1 });

    await loadGrid();

    // Not laid over the grid: the server will never take it.
    expect(useCalendar.getState().days.get(DATE)?.deductions).toBe(0);

    api.saveDay.mockResolvedValueOnce(day({ version: 2, tips: 300 }));

    expect(await saveDay(DATE, { ...toSavePayload(day()), tips: 300 })).not.toBe('queued');
    expect(queue.remove).toHaveBeenCalledWith(DATE);
  });
});

describe('a save that ran into a renewal the server could not make just now', () => {
  it('waits in the queue instead of going back', async () => {
    api.saveDay.mockRejectedValue(new HttpError(503, 'Service Unavailable'));

    const outcome = await saveDay(DATE, { ...toSavePayload(day()), tips: 300 });

    expect(outcome).toBe('queued');
    expect(queue.put).toHaveBeenCalledWith(expect.objectContaining({ date: DATE, body: expect.objectContaining({ tips: 300 }) }));
    expect(useCalendar.getState().days.get(DATE)?.tips).toBe(300);
    expect(useCalendar.getState().dayStatus.get(DATE)).toBe('queued');
  });
});
