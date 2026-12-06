import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * The push token a phone names when it signs out. A phone that opened without
 * a network never registered in that run, and signing out without its token
 * leaves the server sending this account's reminders to a phone it has left.
 * So the token is asked of the system then, if notifications were allowed,
 * and the sign-out does not wait long for it.
 */

const native = vi.hoisted(() => ({
  granted: true,
  /** Null: the system never answers. */
  token: 'ExponentPushToken[system]' as string | null,
  asked: vi.fn(),
  /** The EAS project the build was made with; null for a build made without one. */
  projectId: 'project-1' as string | null,
  tokenAskedWith: [] as unknown[],
}));

vi.mock('expo-router', () => ({ router: { push: vi.fn() } }));
vi.mock('expo-device', () => ({ isDevice: true }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));
vi.mock('expo-notifications', () => ({
  getPermissionsAsync: async () => ({ granted: native.granted }),
  requestPermissionsAsync: native.asked,
  getExpoPushTokenAsync: (options: unknown) => {
    native.tokenAskedWith.push(options);

    return native.token === null ? new Promise(() => undefined) : Promise.resolve({ data: native.token });
  },
}));
vi.mock('@/lib/build-info', () => ({ APP_VERSION: '1.0.0', APP_BUILD: '1', pushProjectId: () => native.projectId }));
vi.mock('@/lib/api', () => ({ api: vi.fn(async () => undefined) }));
vi.mock('@/lib/live-finish', () => ({ writeStartedShift: vi.fn(async () => undefined) }));
vi.mock('@/store/autostart', () => ({ useAutoStart: { getState: () => ({ markFired: vi.fn() }) } }));
vi.mock('@/store/live', () => ({ liveFrom: vi.fn(), useLive: { getState: () => ({ live: null }) } }));

beforeEach(() => {
  vi.resetModules();
  native.granted = true;
  native.token = 'ExponentPushToken[system]';
  native.asked.mockClear();
  native.projectId = 'project-1';
  native.tokenAskedWith.length = 0;
});

afterEach(() => {
  vi.useRealTimers();
});

describe('the push token a phone signs out with', () => {
  it('is asked of the system where this run never registered', async () => {
    const { phoneToken } = await import('@/lib/notifications');

    expect(await phoneToken()).toBe('ExponentPushToken[system]');
    // Named, not left to the library to find: it looks where a build may not have put it.
    expect(native.tokenAskedWith).toEqual([{ projectId: 'project-1' }]);
  });

  it('is none from a build made without an EAS project, which has no token to ask for', async () => {
    native.projectId = null;

    const { phoneToken } = await import('@/lib/notifications');

    expect(await phoneToken()).toBeNull();
    expect(native.tokenAskedWith).toEqual([]);
  });

  it('is none where notifications were never allowed, and nobody is asked to allow them', async () => {
    native.granted = false;

    const { phoneToken } = await import('@/lib/notifications');

    expect(await phoneToken()).toBeNull();
    expect(native.asked).not.toHaveBeenCalled();
  });

  it('is given up on after a few seconds, so the sign-out goes on without it', async () => {
    vi.useFakeTimers();
    native.token = null;

    const { phoneToken } = await import('@/lib/notifications');
    const token = phoneToken();

    await vi.advanceTimersByTimeAsync(3_000);

    expect(await token).toBeNull();
  });
});
