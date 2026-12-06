import { beforeEach, describe, expect, it, vi } from 'vitest';

import { AUTH_PATHS } from '@/lib/auth-session';

/*
 * Signing out of a phone. The session ends on the server, with the phone's
 * push token, so this account's reminders stop reaching a phone it has left;
 * and the phone forgets the person: the bank token and statements, the
 * widget's figures, the running clock, the hours shifts start themselves at,
 * a listing half-written and the edits still waiting for the network. A
 * session the server ended keeps what its owner comes back for, and gives it
 * to nobody else.
 */

const PHONE = 'ExponentPushToken[phone]';

/** AsyncStorage and the keychain, as one place a test can look into. */
const disk = vi.hoisted(() => new Map<string, string>());
const steps = vi.hoisted(() => [] as string[]);
const alerts = vi.hoisted(() => [] as { title: string; buttons: { text: string; onPress?: () => void }[] }[]);

vi.mock('@react-native-async-storage/async-storage', () => ({
  default: {
    getItem: async (key: string) => disk.get(key) ?? null,
    setItem: async (key: string, value: string) => void disk.set(key, value),
    removeItem: async (key: string) => void disk.delete(key),
    multiRemove: async (keys: string[]) => keys.forEach((key) => disk.delete(key)),
  },
}));
vi.mock('expo-secure-store', () => ({
  getItem: () => null,
  setItem: () => undefined,
  getItemAsync: async (key: string) => disk.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => void disk.set(key, value),
  deleteItemAsync: async (key: string) => void disk.delete(key),
}));
vi.mock('expo-constants', () => ({ default: { expoConfig: { extra: {} } } }));
vi.mock('react-native', () => ({
  Platform: { OS: 'ios' },
  Alert: {
    alert: (title: string, _message: string, buttons: { text: string; onPress?: () => void }[]) =>
      void alerts.push({ title, buttons }),
  },
}));
vi.mock('@/lib/notifications', () => ({ phoneToken: async () => PHONE }));
vi.mock('@/lib/wage-watch', () => ({
  watchForWage: vi.fn(async (on: boolean) => void steps.push(`wage-watch ${on ? 'on' : 'off'}`)),
}));
vi.mock('@/lib/live-activity', () => ({ hideShift: vi.fn(async () => void steps.push('lock screen card')) }));
vi.mock('@/lib/use-widget', () => ({ forgetWidget: vi.fn(() => void steps.push('widget')) }));
vi.mock('@/lib/roster-api', () => ({ rosterSavers: { forgetAll: () => undefined } }));

const account = (id: number, which: string) =>
  `${which}.${btoa(JSON.stringify({ 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier': String(id) }))}.sig`;

const A = { access_token: account(1, 'a'), refresh_token: 'refresh-a' };
const B = { access_token: account(2, 'b'), refresh_token: 'refresh-b' };

type Call = { url: string; method?: string; body: unknown; authorization: string | null };

const server = {
  calls: [] as Call[],
  /** Who signs in next. */
  next: A,
  down: false,
  /** Whether the server lets go of every session when asked to. */
  everywhere: true,
  /** Access tokens the server no longer takes. */
  refused: new Set<string>(),
};

const held = (date: string, owner: string) => ({
  id: `${owner}-${date}`,
  at: 1,
  method: 'PUT' as const,
  path: `/shifter/v1/days/${date}`,
  body: { tips: 100, version: 1 },
  days: [date],
  label: date,
  owner,
});

const LIVE = {
  date: '2026-11-20',
  shiftId: 4,
  name: 'Вечер',
  symbol: null,
  startedAt: '2026-11-20T11:00:00.000Z',
  hourlyRate: null,
  plannedStart: '11:00',
  plannedEnd: '22:00',
};

beforeEach(() => {
  vi.resetModules();
  disk.clear();
  steps.length = 0;
  alerts.length = 0;
  server.calls = [];
  server.next = A;
  server.down = false;
  server.everywhere = true;
  server.refused = new Set();

  // What A left on the phone.
  disk.set('shifter.outbox', JSON.stringify([held('2026-11-20', '1'), held('2026-11-21', '7')]));
  disk.set('shifter.mono.token', 'personal-token-of-a');
  disk.set('shifter.mono.setup', '{}');
  disk.set('shifter.mono.cache', '{}');
  disk.set('shifter.live', JSON.stringify(LIVE));
  disk.set('shifter.autostart.rules', JSON.stringify([{ shiftId: 4, at: '11:00', stopAt: null }]));
  disk.set('shifter.gig-draft', '{"title":"Бармен на вечер"}');

  vi.stubGlobal('fetch', async (input: unknown, init?: { method?: string; body?: string; headers?: Record<string, string> }) => {
    const url = String(input);

    steps.push(url.replace('http://localhost:5208', ''));
    server.calls.push({
      url,
      method: init?.method,
      body: init?.body === undefined ? undefined : JSON.parse(init.body),
      authorization: init?.headers?.Authorization ?? null,
    });

    if (server.down) throw new TypeError('Network request failed');

    if (url.endsWith(AUTH_PATHS.login)) return new Response(JSON.stringify(server.next), { status: 200 });

    if (url.endsWith(AUTH_PATHS.logoutEverywhere)) {
      return server.everywhere
        ? new Response(JSON.stringify({ revoked: 2 }), { status: 200 })
        : new Response(JSON.stringify({ message: 'nope' }), { status: 500 });
    }

    if (url.endsWith(AUTH_PATHS.logout)) return new Response(JSON.stringify({ revoked: 1 }), { status: 200 });

    if (url.endsWith(AUTH_PATHS.refresh)) return new Response(JSON.stringify({ message: 'Unauthorized' }), { status: 401 });

    // A day the server takes, for whoever is signed in.
    const bearer = init?.headers?.Authorization;

    if (bearer === undefined || server.refused.has(bearer.slice('Bearer '.length))) {
      return new Response('{}', { status: 401 });
    }

    return new Response(
      JSON.stringify({ date: url.slice(-10), version: 2, shifts: [], sales: [], tips: 100, deductions: 0, note: null }),
      { status: 200 },
    );
  });
});

/** The phone with A signed in, as after a cold start; `opened`: whether a screen has read the queue yet. */
async function phone({ opened = true } = {}) {
  disk.set('shifter.session', JSON.stringify(A));

  const api = await import('@/lib/api');
  const { useSession } = await import('@/store/session');
  const { useOutbox } = await import('@/store/outbox');
  const { useLive } = await import('@/store/live');
  const { useAutoStart } = await import('@/store/autostart');
  const { useMono } = await import('@/store/mono');

  await useSession.getState().hydrate();
  if (opened) await useOutbox.getState().hydrate();
  await useLive.getState().hydrate();
  await useAutoStart.getState().hydrate();

  return { ...api, useSession, useOutbox, useLive, useAutoStart, useMono };
}

const left = () => ({
  bank: ['shifter.mono.token', 'shifter.mono.setup', 'shifter.mono.cache'].filter((key) => disk.has(key)),
  live: disk.has('shifter.live'),
  autostart: disk.has('shifter.autostart.rules'),
  draft: disk.has('shifter.gig-draft'),
  queue: (JSON.parse(disk.get('shifter.outbox') ?? '[]') as { owner: string }[]).map((entry) => entry.owner).sort(),
});

describe('signing out', () => {
  it('ends the session on the server with the phone’s push token, then forgets the person, then the session', async () => {
    const { useSession, useOutbox, useLive, useAutoStart, getSession } = await phone();

    await useSession.getState().signOut();

    const logout = server.calls.find((call) => call.url.endsWith(AUTH_PATHS.logout));

    expect(logout?.body).toEqual({ refresh_token: A.refresh_token, device_token: PHONE });
    expect(steps.indexOf(AUTH_PATHS.logout)).toBeLessThan(steps.indexOf('wage-watch off'));
    expect(steps).toEqual(expect.arrayContaining(['wage-watch off', 'widget', 'lock screen card']));

    expect(getSession()).toBeNull();
    expect(useSession.getState().session).toBeNull();
    expect(disk.has('shifter.session')).toBe(false);

    // Everything of A's is gone; the edits of somebody who signed out before stay theirs.
    expect(left()).toEqual({ bank: [], live: false, autostart: false, draft: false, queue: ['7'] });
    expect(useOutbox.getState().pending).toEqual([]);
    expect(useLive.getState().live).toBeNull();
    expect(useAutoStart.getState().rules).toEqual([]);
  });

  it('ends on the phone even with no network at all', async () => {
    const { useSession } = await phone();

    server.down = true;

    await useSession.getState().signOut();

    expect(useSession.getState().session).toBeNull();
    expect(left().bank).toEqual([]);
    expect(left().queue).toEqual(['7']);
  });

  it('leaves nothing of the last account to the next one, whose own work goes out under them', async () => {
    const { useSession, useOutbox } = await phone();

    await useSession.getState().signOut();

    server.next = B;
    server.calls = [];

    await useSession.getState().signIn('b', 'password');
    await useOutbox.getState().regroup();
    await useOutbox.getState().flush();

    expect(useOutbox.getState().pending).toEqual([]);
    expect(server.calls.filter((call) => call.url.includes('/shifter/v1/days/'))).toEqual([]);
  });

  it('before any screen read the queue, takes only this account’s edits off the disk', async () => {
    const { useSession } = await phone({ opened: false });

    await useSession.getState().signOut();

    expect(left().queue).toEqual(['7']);
  });

  it('without a session to end, as after the account was removed, still forgets the person', async () => {
    const { useSession } = await phone();

    await useSession.getState().signOut({ gone: true });

    expect(server.calls.some((call) => call.url.endsWith(AUTH_PATHS.logout))).toBe(false);
    expect(left()).toEqual({ bank: [], live: false, autostart: false, draft: false, queue: ['7'] });
  });
});

describe('the question before signing out', () => {
  it('counts the edits the server turned down, which signing out would take off the phone too', async () => {
    const { useOutbox, useSession } = await phone({ opened: false });
    const { askBeforeLeaving } = await import('@/lib/leaving');

    disk.set('shifter.outbox', JSON.stringify([held('2026-11-21', '7')]));
    disk.set('shifter.outbox.refused', JSON.stringify([held('2026-11-20', '1')]));

    const leave = vi.fn(() => useSession.getState().signOut());

    await askBeforeLeaving(leave);

    expect(leave).not.toHaveBeenCalled();
    expect(alerts).toHaveLength(1);
    expect(useOutbox.getState().turnedDown).toHaveLength(1);
  });

  it('sends them again when asked to send first, and asks again while the server still turns them down', async () => {
    const { useOutbox, useSession } = await phone();
    const { askBeforeLeaving } = await import('@/lib/leaving');

    // Nothing waiting but one day the server turned down earlier.
    await useOutbox.getState().forget();
    await useOutbox.getState().noteRefused(held('2026-11-20', '1'));

    const leave = vi.fn(() => useSession.getState().signOut());

    await askBeforeLeaving(leave);
    alerts[0].buttons.find((button) => button.text === 'Отправить и выйти')?.onPress?.();

    // The server takes the day this time: nothing is left, and the person goes.
    await vi.waitFor(() => expect(leave).toHaveBeenCalled());
    expect(server.calls.filter((call) => call.url.endsWith('/shifter/v1/days/2026-11-20'))).toHaveLength(1);
  });

  it('leaves at once when nothing is waiting', async () => {
    const { useOutbox, useSession } = await phone();
    const { askBeforeLeaving } = await import('@/lib/leaving');

    await useOutbox.getState().forget();

    const leave = vi.fn(() => useSession.getState().signOut());

    await askBeforeLeaving(leave);

    expect(leave).toHaveBeenCalled();
    expect(alerts).toEqual([]);
  });
});

describe('signing out everywhere', () => {
  it('asks the server, then forgets the person here', async () => {
    const { useSession } = await phone();

    await useSession.getState().signOutEverywhere();

    const call = server.calls.find((entry) => entry.url.endsWith(AUTH_PATHS.logoutEverywhere));

    expect(call?.authorization).toBe(`Bearer ${A.access_token}`);
    expect(useSession.getState().session).toBeNull();
    expect(left().bank).toEqual([]);
  });

  it('stays signed in when the server could not be told, so the person can try again', async () => {
    const { useSession } = await phone();

    server.everywhere = false;

    await expect(useSession.getState().signOutEverywhere()).rejects.toBeDefined();
    expect(useSession.getState().session).toEqual(A);
    expect(left().bank).toHaveLength(3);
  });
});

describe('a session the server ended', () => {
  async function ended() {
    const tools = await phone();

    // Any request: the access token is refused and so is the refresh token.
    server.refused.add(A.access_token);
    await tools.api('/shifter/v1/shifts').catch(() => undefined);
    // The bank goes at once, in the background.
    await vi.waitFor(() => {
      expect(left().bank).toEqual([]);
      expect(steps).toContain('wage-watch off');
    });

    return tools;
  }

  it('takes the bank and keeps the rest for its owner', async () => {
    const { useSession } = await ended();

    expect(useSession.getState().session).toBeNull();
    expect(steps).toContain('wage-watch off');
    expect(left()).toEqual({ bank: [], live: true, autostart: true, draft: true, queue: ['1', '7'] });
  });

  it('gives its owner, signing in again, their clock and their edits, which go out', async () => {
    const { useSession, useOutbox, useLive } = await ended();

    server.next = { access_token: account(1, 'a-again'), refresh_token: 'refresh-a-again' };
    await useSession.getState().signIn('a', 'password');
    await useOutbox.getState().regroup();
    await useOutbox.getState().flush();

    expect(useLive.getState().live?.date).toBe(LIVE.date);
    expect(server.calls.filter((call) => call.url.endsWith('/shifter/v1/days/2026-11-20'))).toHaveLength(1);
    expect(left().queue).toEqual(['7']);
  });

  it('gives somebody else signing in nothing of it, and sends none of its edits under them', async () => {
    const { useSession, useOutbox, useLive, useAutoStart } = await ended();

    server.next = B;
    server.calls = [];
    await useSession.getState().signIn('b', 'password');
    await useOutbox.getState().regroup();
    await useOutbox.getState().flush();

    expect(useLive.getState().live).toBeNull();
    expect(useAutoStart.getState().rules).toEqual([]);
    expect(left()).toEqual({ bank: [], live: false, autostart: false, draft: false, queue: ['1', '7'] });
    expect(server.calls.filter((call) => call.url.includes('/shifter/v1/days/'))).toEqual([]);
  });
});
