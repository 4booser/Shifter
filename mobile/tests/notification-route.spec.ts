/// <reference types="node" />
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * Where a tap on a notification takes the app: to a screen of its own, and
 * nowhere else. The rule is the one the site follows for the page to come back
 * to after signing in, and comes in here through the phone's own alias, so a
 * broken alias fails here rather than on a device.
 *
 * The last block runs the real listener. Everything it stands on that needs a
 * device is stood in for; the path from a tap to the router is the app's own.
 */

const native = vi.hoisted(() => ({
  listeners: [] as ((response: unknown) => void)[],
  push: vi.fn(),
}));

vi.mock('expo-router', () => ({ router: { push: native.push } }));
vi.mock('expo-device', () => ({ isDevice: false }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));

vi.mock('expo-notifications', () => ({
  setNotificationHandler: vi.fn(),
  setNotificationCategoryAsync: vi.fn(async () => undefined),
  addNotificationResponseReceivedListener: (listener: (response: unknown) => void) => {
    native.listeners.push(listener);

    return { remove: vi.fn() };
  },
}));

vi.mock('@/lib/api', () => ({ api: vi.fn(async () => ({ days: [] })) }));
vi.mock('@/lib/live-finish', () => ({ writeStartedShift: vi.fn(async () => undefined) }));
vi.mock('@/store/autostart', () => ({ useAutoStart: { getState: () => ({ markFired: vi.fn() }) } }));
vi.mock('@/store/live', () => ({
  liveFrom: vi.fn(),
  useLive: { getState: () => ({ hydrate: async () => undefined, live: null, start: vi.fn() }) },
}));

import { notificationRoute } from '@/lib/notification-route';
import { wireNotificationTaps } from '@/lib/notifications';
import { ownPath } from '@/lib/own-path';

interface Cases {
  own: string[];
  not_own: string[];
}

const CASES: Cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/navigation/own-path.cases.json'), 'utf8'),
);

/** Every path the server puts into a notification today. */
const SENT = ['/', '/dashboard', '/payouts', '/stats', '/account', '/gigs', '/my-listings', '/schedule', '/schedule?team=12', '/team', '/day/2026-12-03'];

/** The web pages the app answers on another screen. */
const ELSEWHERE: Record<string, string> = { '/dashboard': '/', '/team': '/schedule' };

/** What the router opens outside the app instead of inside it: an address with a scheme, or one that starts with two slashes. */
const leavesTheApp = (href: string): boolean =>
  /^([\w\d_+.-]+:)?\/\//.test(href) || /^[a-zA-Z][\w+.-]*:/.test(href);

describe('a path of the app’s own', () => {
  it('has cases to run', () => {
    expect(CASES.own.length).toBeGreaterThan(5);
    expect(CASES.not_own.length).toBeGreaterThan(20);
  });

  it.each(CASES.own)('is %j', (address) => {
    expect(ownPath(address)).toBe(address);
  });

  it.each(CASES.not_own)('is not %j', (address) => {
    expect(ownPath(address)).toBeNull();
  });

  it.each([undefined, null, 7, true, {}, ['/payouts']])('is not %j, which is no text at all', (value) => {
    expect(ownPath(value)).toBeNull();
  });
});

describe('the screen a notification opens', () => {
  it.each(SENT)('is the one the server named: %s', (sent) => {
    // The server speaks in web paths, the calendar is the first tab here, and
    // somebody waiting to be let into a team is answered on the rota tab.
    expect(notificationRoute(sent)).toBe(ELSEWHERE[sent] ?? sent);
  });

  it.each(CASES.own)('is a screen of the app for %j', (address) => {
    const route = notificationRoute(address);

    expect(route).not.toBeNull();
    expect(leavesTheApp(route!)).toBe(false);
  });

  it.each(CASES.not_own)('is none for %j', (address) => {
    expect(notificationRoute(address)).toBeNull();
  });

  it('is none when the notification carries no path', () => {
    expect(notificationRoute(undefined)).toBeNull();
    expect(notificationRoute(null)).toBeNull();
    expect(notificationRoute({ pathname: '/payouts' })).toBeNull();
  });
});

describe('a tap on a notification', () => {
  /** A tap as the system reports it: on the notification itself, or on one of its buttons. */
  const tap = (data: unknown, actionIdentifier = 'expo.modules.notifications.actions.DEFAULT') => {
    expect(native.listeners.length).toBeGreaterThan(0);

    native.listeners[native.listeners.length - 1]({
      actionIdentifier,
      notification: { request: { content: { data } } },
    });
  };

  beforeEach(() => {
    native.listeners.length = 0;
    native.push.mockClear();

    wireNotificationTaps();
  });

  it.each(SENT)('opens the screen the server named: %s', (sent) => {
    tap({ path: sent });

    expect(native.push).toHaveBeenCalledExactlyOnceWith(ELSEWHERE[sent] ?? sent);
  });

  it.each(CASES.not_own)('opens nothing more for %j', (address) => {
    tap({ path: address });

    expect(native.push).not.toHaveBeenCalled();
  });

  it('opens nothing more when there is no path, or no data at all', () => {
    tap({});
    tap(null);
    tap({ path: 7 });

    expect(native.push).not.toHaveBeenCalled();
  });

  it('opens the payouts from the button that records one', () => {
    tap({ path: '/gigs' }, 'record');

    expect(native.push).toHaveBeenCalledExactlyOnceWith('/(tabs)/payouts');
  });
});
