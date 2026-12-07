import { beforeEach, describe, expect, it, vi } from 'vitest';

import { HttpError } from '@/lib/api/http';
import { calendarApi } from '@/lib/api/calendar';
import { CalendarDayData, DaysResponse, EMPTY_SUMMARY, ShiftTemplate, WorkLocation } from '@/lib/calendar/models';
import { shiftDays, todayKey } from '@/lib/calendar/calendar-date';
import { loadCatalogues, loadClockDays, loadGrid, loadSummary, useCalendar } from '@/lib/store/calendar';
import { offlineQueue } from '@/lib/store/offline';

/*
 * What the calendar knows about its own loads. An account with a year of
 * shifts in it looks exactly like a new one while its lists are on the way,
 * and like one whose month earned nothing while its totals are: neither may
 * be read off empty lists and zeros.
 */

vi.mock('@/lib/api/calendar', () => ({
  calendarApi: {
    shifts: vi.fn(),
    sales: vi.fn(),
    locations: vi.fn(),
    eventTemplates: vi.fn(),
    days: vi.fn(),
    payouts: vi.fn(),
  },
}));

vi.mock('@/lib/store/offline', () => ({
  offlineQueue: { all: vi.fn(), put: vi.fn(), remove: vi.fn() },
}));

const api = vi.mocked(calendarApi);

const flush = async () => {
  for (let index = 0; index < 20; index += 1) await Promise.resolve();
};

/** A request held open until the test answers it. */
function held<T>() {
  let resolve!: (value: T) => void;
  let reject!: (error: unknown) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });

  return { promise, resolve, reject };
}

const place = { id: 1, name: 'Бар', archived: false } as WorkLocation;
const template = { id: 1, name: 'Смена', archived: false } as ShiftTemplate;
const totals = (earned: number): DaysResponse => ({ ...EMPTY_SUMMARY, total_earned: earned });

beforeEach(() => {
  vi.clearAllMocks();
  vi.stubGlobal('location', { origin: 'http://localhost' });

  api.shifts.mockResolvedValue([template]);
  api.sales.mockResolvedValue([]);
  api.locations.mockResolvedValue([place]);
  api.eventTemplates.mockResolvedValue([]);
  api.days.mockResolvedValue({ ...EMPTY_SUMMARY, days: [] });
  api.payouts.mockResolvedValue([]);
  vi.mocked(offlineQueue.all).mockResolvedValue([]);

  useCalendar.setState({
    templates: [],
    positions: [],
    locations: [],
    eventTemplates: [],
    cataloguesStatus: 'idle',
    summaryStatus: 'idle',
    loadError: null,
    error: null,
    summary: EMPTY_SUMMARY,
    summaryFor: null,
    summaryPeriod: 'month',
    days: new Map(),
  });
});

describe('the lists', () => {
  it('are read once when the frame and the page both ask for them at the same moment', async () => {
    await Promise.all([loadCatalogues(), loadCatalogues()]);

    expect(api.shifts).toHaveBeenCalledTimes(1);
    expect(api.locations).toHaveBeenCalledTimes(1);
    expect(api.sales).toHaveBeenCalledTimes(1);
    expect(api.eventTemplates).toHaveBeenCalledTimes(1);
  });

  it('are read again when a caller has just changed one of them', async () => {
    const first = loadCatalogues();
    const forced = loadCatalogues({ force: true });

    await Promise.all([first, forced]);

    expect(api.locations).toHaveBeenCalledTimes(2);
  });

  it('are not called ready until they have arrived, and arrive together with it', async () => {
    const places = held<WorkLocation[]>();

    api.locations.mockReturnValue(places.promise);

    const seen: { status: string; places: number }[] = [];
    const stop = useCalendar.subscribe((state) => seen.push({ status: state.cataloguesStatus, places: state.locations.length }));
    const read = loadCatalogues();

    expect(useCalendar.getState().cataloguesStatus).toBe('loading');

    places.resolve([place]);
    await read;
    stop();

    expect(useCalendar.getState().cataloguesStatus).toBe('ready');
    // Never "ready" with the lists still empty: that is the moment the
    // first-run wizard used to flash for an account that has everything.
    expect(seen.filter((entry) => entry.status === 'ready' && entry.places === 0)).toEqual([]);
  });

  it('that could not be read say so instead of looking like a new account', async () => {
    api.locations.mockRejectedValue(new HttpError(503, 'Service Unavailable'));

    await loadCatalogues();

    const state = useCalendar.getState();

    expect(state.cataloguesStatus).toBe('error');
    expect(state.loadError).not.toBeNull();
    expect(state.loadError).not.toContain('Service Unavailable');
  });

  it('once read, stay ready when a later read fails', async () => {
    await loadCatalogues();

    api.locations.mockRejectedValue(new HttpError(500, 'Internal server error.'));
    await loadCatalogues({ force: true });

    const state = useCalendar.getState();

    expect(state.cataloguesStatus).toBe('ready');
    expect(state.locations).toEqual([place]);
  });
});

describe('the totals', () => {
  it('are asked for all at once, not one after another', async () => {
    const month = held<DaysResponse>();

    api.days.mockReturnValueOnce(month.promise);

    const read = loadSummary();

    await flush();

    // The month is still out, and the window before it and the payouts are
    // already on their way beside it.
    expect(api.days.mock.calls.length).toBeGreaterThanOrEqual(2);
    expect(api.payouts).toHaveBeenCalledTimes(1);

    month.resolve(totals(100));
    await read;

    expect(useCalendar.getState().summaryStatus).toBe('ready');
  });

  it('of a read overtaken by a newer one are dropped', async () => {
    const slow = held<DaysResponse>();

    api.days.mockReturnValueOnce(slow.promise);

    const old = loadSummary();

    api.days.mockResolvedValue(totals(5));
    await loadSummary();

    slow.resolve(totals(999));
    await old;

    expect(useCalendar.getState().summary.total_earned).toBe(5);
  });

  it('say which dates they were read for, and keep saying so while the next period is on the way', async () => {
    const month = useCalendar.getState().month;

    useCalendar.setState({ month: { year: 2026, month: 3 } });
    await loadSummary();

    expect(useCalendar.getState().summaryFor).toEqual({ from: '2026-03-01', to: '2026-03-31' });

    // The arrow pressed: the month on screen is April at once, its totals not yet.
    const april = held<DaysResponse>();

    api.days.mockReturnValueOnce(april.promise);
    useCalendar.setState({ month: { year: 2026, month: 4 } });

    const read = loadSummary();

    await flush();

    expect(useCalendar.getState().summaryStatus).toBe('ready');
    expect(useCalendar.getState().summaryFor).toEqual({ from: '2026-03-01', to: '2026-03-31' });

    april.resolve(totals(7));
    await read;

    expect(useCalendar.getState().summaryFor).toEqual({ from: '2026-04-01', to: '2026-04-30' });
    useCalendar.setState({ month });
  });

  it('that could not be read leave no zeros to be read as a month with nothing in it', async () => {
    api.days.mockRejectedValue(new HttpError(500, 'Internal server error.'));

    await loadSummary();

    expect(useCalendar.getState().summaryStatus).toBe('error');
  });
});

describe('a read again that cannot reach the server', () => {
  const offline = () => new TypeError('Failed to fetch');
  const limited = () => new HttpError(429, 'Too many requests.', null, 1);
  const shown = { date: '2026-03-10', version: 3, shifts: [], sales: [], tips: 40 } as unknown as CalendarDayData;

  beforeEach(() => {
    useCalendar.setState({ month: { year: 2026, month: 3 }, summaryPeriod: 'month' });
  });

  it.each([
    ['with no network', offline],
    ['over a limit', limited],
  ])('of the totals on screen, %s, leaves them on screen rather than say they could not be loaded', async (_, error) => {
    api.days.mockResolvedValue(totals(800));
    api.payouts.mockResolvedValue([{ id: 1 } as never]);
    await loadSummary();

    api.days.mockRejectedValue(error());
    api.payouts.mockRejectedValue(error());
    await loadSummary();

    const state = useCalendar.getState();

    expect(state.summaryStatus).toBe('ready');
    expect(state.summary.total_earned).toBe(800);
    expect(state.payouts).toHaveLength(1);
    expect(state.loadError).toBeNull();
    expect(state.error).toBeNull();
  });

  it('of a period never read says it could not be read', async () => {
    api.days.mockResolvedValue(totals(800));
    await loadSummary();

    // Another month, opened with no network: its totals are not March's.
    useCalendar.setState({ month: { year: 2026, month: 4 } });
    api.days.mockRejectedValue(offline());
    await loadSummary();

    expect(useCalendar.getState().summaryStatus).toBe('error');

    // March again, still with no network: what was read for it stands.
    useCalendar.setState({ month: { year: 2026, month: 3 } });
    await loadSummary();

    expect(useCalendar.getState()).toMatchObject({ summaryStatus: 'ready', loadError: null });
    expect(useCalendar.getState().summary.total_earned).toBe(800);
  });

  it.each([
    ['with no network', offline],
    ['over a limit', limited],
  ])('of the grid on screen, %s, keeps its days and raises no alarm', async (_, error) => {
    api.days.mockResolvedValue({ ...EMPTY_SUMMARY, days: [shown] });
    await loadGrid();

    api.days.mockRejectedValue(error());
    await loadGrid();

    expect(useCalendar.getState().days.get(shown.date)).toEqual(shown);
    expect(useCalendar.getState().error).toBeNull();
  });

  it('of the grid on screen that the server refused says so, whatever the browser thinks of its network', async () => {
    api.days.mockResolvedValue({ ...EMPTY_SUMMARY, days: [shown] });
    await loadGrid();

    vi.stubGlobal('navigator', { onLine: false });
    api.days.mockRejectedValue(new HttpError(500, 'Internal server error.'));

    try {
      await loadGrid();
    } finally {
      vi.unstubAllGlobals();
    }

    expect(useCalendar.getState().error).not.toBeNull();
  });

  it('of a grid never read says why it is empty', async () => {
    api.days.mockResolvedValue({ ...EMPTY_SUMMARY, days: [shown] });
    await loadGrid();

    useCalendar.setState({ month: { year: 2026, month: 7 } });
    api.days.mockRejectedValue(offline());
    await loadGrid();

    expect(useCalendar.getState().error).not.toBeNull();
  });
});

describe('the clock’s first read', () => {
  it('is not taken for a change, and reads no totals of its own', async () => {
    const today = todayKey();

    api.days.mockResolvedValue({
      ...EMPTY_SUMMARY,
      days: [{ date: today, version: 1, shifts: [], sales: [] } as unknown as CalendarDayData],
    });

    await loadClockDays();
    await flush();

    // The one read of yesterday and today, and nothing for the totals.
    expect(api.days).toHaveBeenCalledTimes(1);
    expect(api.payouts).not.toHaveBeenCalled();
    expect(useCalendar.getState().days.has(today)).toBe(true);
  });

  it('that finds a day moved since the store read it asks for the totals again', async () => {
    const today = todayKey();
    const was = { date: today, version: 1, shifts: [], sales: [], tips: null } as unknown as CalendarDayData;

    useCalendar.setState({ days: new Map([[today, was], [shiftDays(today, -1), { ...was, date: shiftDays(today, -1) }]]) });
    api.days.mockResolvedValue({ ...EMPTY_SUMMARY, days: [{ ...was, version: 2, tips: 50 } as CalendarDayData] });

    await loadClockDays();
    await flush();

    expect(api.payouts).toHaveBeenCalledTimes(1);
  });

  it('that finds a day logged on another device since asks for the totals again', async () => {
    const today = todayKey();

    // The store holds no today: this tab never saw it, and the phone has just logged it.
    api.days.mockResolvedValue({
      ...EMPTY_SUMMARY,
      days: [{ date: today, version: 1, shifts: [], sales: [], tips: 50 } as unknown as CalendarDayData],
    });

    await loadClockDays();
    await flush();

    expect(useCalendar.getState().days.has(today)).toBe(true);
    expect(api.payouts).toHaveBeenCalledTimes(1);
  });
});
