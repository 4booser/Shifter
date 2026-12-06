import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * A tap on a notification that starts the app. The library hands that tap to
 * JavaScript before anything is listening, so the listener never hears it;
 * it waits as the last response instead. The app reads it once, acts on it as
 * on any tap, and clears it, so the next start does not open it again.
 */

const native = vi.hoisted(() => ({
  listeners: [] as ((response: unknown) => void)[],
  last: null as unknown,
  cleared: 0,
  push: vi.fn(),
  start: vi.fn(),
  days: { days: [] as unknown[] },
}));

vi.mock('expo-router', () => ({ router: { push: native.push } }));
vi.mock('expo-device', () => ({ isDevice: true }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));
vi.mock('expo-notifications', () => ({
  setNotificationHandler: vi.fn(),
  setNotificationCategoryAsync: vi.fn(async () => undefined),
  addNotificationResponseReceivedListener: (listener: (response: unknown) => void) => {
    native.listeners.push(listener);

    return { remove: vi.fn() };
  },
  getLastNotificationResponse: () => native.last,
  clearLastNotificationResponse: () => {
    native.cleared += 1;
    native.last = null;
  },
}));
vi.mock('@/lib/build-info', () => ({ pushProjectId: () => 'project-1' }));
vi.mock('@/lib/diagnostics', () => ({ reportProblem: vi.fn() }));
vi.mock('@/lib/api', () => ({
  api: vi.fn(async (path: string) => (path.startsWith('/shifter/v1/days') ? native.days : [])),
  ApiError: class extends Error {},
  NoAnswer: class extends Error {},
}));
vi.mock('@/lib/live-finish', () => ({ writeStartedShift: vi.fn(async () => undefined) }));
vi.mock('@/store/autostart', () => ({ useAutoStart: { getState: () => ({ markFired: vi.fn() }) } }));
vi.mock('@/store/live', () => ({
  liveFrom: (date: string, plan: { shift_id: number }) => ({ shiftId: plan.shift_id, date }),
  useLive: { getState: () => ({ hydrate: async () => undefined, live: null, start: native.start }) },
}));

/** A tap as the system reports it. */
const response = (identifier: string, data: unknown, actionIdentifier = 'expo.modules.notifications.actions.DEFAULT') => ({
  actionIdentifier,
  notification: { request: { identifier, content: { data } } },
});

beforeEach(() => {
  vi.resetModules();
  native.listeners.length = 0;
  native.last = null;
  native.cleared = 0;
  native.push.mockClear();
  native.start.mockClear();
  native.days = { days: [] };
});

describe('a notification tap that started the app', () => {
  it('opens the day it named', async () => {
    native.last = response('unclosed-1', { path: '/day/2026-12-02' });

    const { wireNotificationTaps } = await import('@/lib/notifications');

    wireNotificationTaps();

    expect(native.push).toHaveBeenCalledExactlyOnceWith('/day/2026-12-02');
    expect(native.cleared).toBe(1);
  });

  it('starts today’s shift from the «start» button', async () => {
    native.days = {
      days: [{ shifts: [{ shift_id: 7, worked: false, needs_cover: false }] }],
    };
    native.last = response('shift-1', { path: '/' }, 'start');

    const { wireNotificationTaps } = await import('@/lib/notifications');

    wireNotificationTaps();

    await vi.waitFor(() => expect(native.push).toHaveBeenCalledWith('/live'));
    expect(native.start).toHaveBeenCalledOnce();
    expect(native.start.mock.calls[0][0]).toMatchObject({ shiftId: 7 });
  });

  it('is acted on once, though the listener hears the same tap as well', async () => {
    const tap = response('unclosed-2', { path: '/payouts' });

    native.last = tap;

    const { wireNotificationTaps } = await import('@/lib/notifications');

    wireNotificationTaps();
    native.listeners[native.listeners.length - 1](tap);

    expect(native.push).toHaveBeenCalledExactlyOnceWith('/payouts');
  });

  it('is not acted on again when the taps are wired again in the same run, after signing in anew', async () => {
    const tap = response('unclosed-3', { path: '/day/2026-12-02' });

    native.last = tap;

    const { wireNotificationTaps } = await import('@/lib/notifications');

    wireNotificationTaps();

    // Cleared once read, and remembered: even a library that handed it over
    // a second time would not open the day again.
    native.last = tap;
    wireNotificationTaps();

    expect(native.push).toHaveBeenCalledExactlyOnceWith('/day/2026-12-02');
  });

  it('is nothing at all on an ordinary start', async () => {
    const { wireNotificationTaps } = await import('@/lib/notifications');

    wireNotificationTaps();

    expect(native.push).not.toHaveBeenCalled();
    expect(native.cleared).toBe(0);
  });

  it('opens nothing for a path that is not the app’s, as a tap while running would not', async () => {
    native.last = response('odd-1', { path: 'https://example.com/day' });

    const { wireNotificationTaps } = await import('@/lib/notifications');

    wireNotificationTaps();

    expect(native.push).not.toHaveBeenCalled();
    expect(native.cleared).toBe(1);
  });
});
