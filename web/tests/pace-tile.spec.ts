import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { TileStrip } from '@/components/dashboard/tiles';
import { calendarApi } from '@/lib/api/calendar';
import { EMPTY_SUMMARY } from '@/lib/calendar/models';

/**
 * The real strip with its real effects, on a few lines of hooks, as the live
 * bar's test does it. Nothing is drawn: what matters is what it asks for.
 */

const hooks = vi.hoisted(() => {
  interface Effect {
    deps: unknown[] | undefined;
    cleanup?: void | (() => void);
  }

  let slots: unknown[] = [];
  let at = 0;
  let queued: (() => void)[] = [];
  let component: () => unknown = () => undefined;

  const slot = <T,>(start: () => T): { index: number; value: T } => {
    const index = at;

    at += 1;

    if (index >= slots.length) slots.push(start());

    return { index, value: slots[index] as T };
  };

  const render = () => {
    at = 0;
    queued = [];
    component();

    for (const run of queued) run();
  };

  return {
    mount(next: () => unknown) {
      slots = [];
      component = next;
      render();
    },

    render,

    unmount() {
      for (const held of slots) (held as Effect | null)?.cleanup?.();

      component = () => undefined;
    },

    useState<T>(initial: T) {
      const { index, value } = slot(() => initial);

      const change = (next: T | ((held: T) => T)) => {
        slots[index] = typeof next === 'function' ? (next as (held: T) => T)(slots[index] as T) : next;
      };

      return [value, change] as const;
    },

    useRef<T>(initial: T) {
      return slot(() => ({ current: initial })).value;
    },

    useMemo<T>(make: () => T) {
      return make();
    },

    useEffect(effect: () => void | (() => void), deps?: unknown[]) {
      const { index, value } = slot((): Effect | null => null);
      const same = value !== null && deps?.every((dep, place) => Object.is(dep, value.deps?.[place])) === true;

      if (same) return;

      queued.push(() => {
        value?.cleanup?.();
        slots[index] = { deps, cleanup: effect() };
      });
    },
  };
});

vi.mock('react', async (original) => ({
  ...(await original<typeof import('react')>()),
  useState: hooks.useState,
  useRef: hooks.useRef,
  useMemo: hooks.useMemo,
  useEffect: hooks.useEffect,
}));

const state = vi.hoisted(() => ({
  tiles: ['today'] as string[],
  days: new Map(),
}));

vi.mock('@/lib/settings/store', () => ({
  useSettings: (pick: (held: unknown) => unknown) =>
    pick({ settings: { dashboardTiles: state.tiles }, update: () => undefined }),
}));

vi.mock('@/lib/store/calendar', () => ({
  useCalendar: (pick: (held: unknown) => unknown) => pick({ days: state.days, templates: [], saving: false }),
}));

vi.mock('@/lib/i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }));

vi.mock('@/lib/api/calendar', () => ({
  calendarApi: {
    days: vi.fn(),
    goals: vi.fn(),
    schedule: vi.fn(),
  },
}));

const api = vi.mocked(calendarApi);

beforeEach(() => {
  vi.clearAllMocks();
  vi.useFakeTimers({ now: new Date(2026, 11, 3, 12), toFake: ['Date', 'setTimeout', 'clearTimeout'] });

  state.tiles = ['today'];
  api.days.mockResolvedValue({ ...EMPTY_SUMMARY, days: [] });
  api.goals.mockResolvedValue([]);
  api.schedule.mockRejectedValue(new Error('not asked here'));
});

afterEach(() => {
  hooks.unmount();
  vi.useRealTimers();
});

const askedForTheMonth = () => api.days.mock.calls.some(([from, to]) => from === '2026-12-01' && to === '2026-12-31');

describe('the «Heading for» tile', () => {
  it('reads the month when it is on the strip from the start', () => {
    state.tiles = ['today', 'pace'];
    hooks.mount(TileStrip);
    vi.advanceTimersByTime(400);

    expect(askedForTheMonth()).toBe(true);
  });

  it('does not read the month for a strip without it', () => {
    hooks.mount(TileStrip);
    vi.advanceTimersByTime(400);

    expect(askedForTheMonth()).toBe(false);
  });

  it('reads the month when it is switched on later, without waiting for a save', () => {
    // Read only after a save, a tile put on the strip later forecast from the
    // days alone, without the wage in the month's total, and said another
    // sum than the statistics and the day's summary.
    hooks.mount(TileStrip);
    vi.advanceTimersByTime(400);

    state.tiles = ['today', 'pace'];
    hooks.render();
    vi.advanceTimersByTime(400);

    expect(askedForTheMonth()).toBe(true);
  });
});
