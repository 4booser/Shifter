import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * The secret an installation sends with its push token. Made once and kept,
 * so the server can tell the same phone signing into another account from a
 * token turning up anywhere else. Where the store keeps nothing, the token
 * goes without one rather than with a secret the phone will never send again.
 */

const store = vi.hoisted(() => ({ items: new Map<string, string>(), keeps: true }));
const sent = vi.hoisted(() => ({ calls: [] as unknown[][] }));

vi.mock('expo-secure-store', () => ({
  AFTER_FIRST_UNLOCK_THIS_DEVICE_ONLY: 'this-device',
  getItemAsync: async (key: string) => store.items.get(key) ?? null,
  setItemAsync: async (key: string, value: string) => {
    if (store.keeps) store.items.set(key, value);
  },
}));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));
vi.mock('expo-router', () => ({ router: { push: vi.fn() } }));
vi.mock('expo-device', () => ({ isDevice: true }));
vi.mock('expo-notifications', () => ({
  getPermissionsAsync: async () => ({ granted: true }),
  requestPermissionsAsync: async () => ({ granted: true }),
  getExpoPushTokenAsync: async () => ({ data: 'ExponentPushToken[phone]' }),
  setNotificationChannelAsync: async () => undefined,
}));
// A build that names its EAS project: without one nothing is registered at all.
vi.mock('@/lib/build-info', () => ({ pushProjectId: () => 'project-1' }));
vi.mock('@/lib/diagnostics', () => ({ reportProblem: vi.fn() }));
vi.mock('@/lib/api', () => ({
  api: vi.fn(async (...args: unknown[]) => {
    sent.calls.push(args);
  }),
}));
vi.mock('@/lib/live-finish', () => ({ writeStartedShift: vi.fn(async () => undefined) }));
vi.mock('@/store/autostart', () => ({ useAutoStart: { getState: () => ({ markFired: vi.fn() }) } }));
vi.mock('@/store/live', () => ({ liveFrom: vi.fn(), useLive: { getState: () => ({ live: null }) } }));

beforeEach(() => {
  vi.resetModules();
  store.items.clear();
  store.keeps = true;
  sent.calls = [];
});

describe('the installation secret', () => {
  it('is made once, long and random, and found again on the next launch', async () => {
    const first = await (await import('@/lib/install-secret')).installSecret();

    expect(first).toMatch(/^[0-9a-f]{64}$/);

    vi.resetModules();

    expect(await (await import('@/lib/install-secret')).installSecret()).toBe(first);
  });

  it('is none where the store keeps nothing, and asked for again later', async () => {
    store.keeps = false;

    const { installSecret } = await import('@/lib/install-secret');

    expect(await installSecret()).toBeNull();

    store.keeps = true;

    expect(await installSecret()).toMatch(/^[0-9a-f]{64}$/);
  });

  it('goes to the server with the push token', async () => {
    const { installSecret } = await import('@/lib/install-secret');
    const { registerForPush } = await import('@/lib/notifications');

    expect(await registerForPush('ru')).toBe('ExponentPushToken[phone]');

    const [path, init] = sent.calls[0] as [string, { body: Record<string, unknown> }];

    expect(path).toBe('/shifter/v1/push/device');
    expect(init.body.token).toBe('ExponentPushToken[phone]');
    expect(init.body.install_secret).toBe(await installSecret());
  });
});
