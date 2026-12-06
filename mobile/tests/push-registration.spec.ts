import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * Registering a phone for pushes, and every way that can stop short. Each
 * one ends in a state the notifications screen can name, and the ones nobody
 * chose are reported to the server, rather than all of them ending in a
 * caught exception and «the switches will appear on a real phone».
 */

const native = vi.hoisted(() => ({
  isDevice: true,
  projectId: 'project-1' as string | null,
  granted: true,
  token: (async () => ({ data: 'ExponentPushToken[abc]' })) as (options: unknown) => Promise<{ data: string }>,
  tokenAskedWith: [] as unknown[],
  server: vi.fn(async (_path: string, _options?: unknown): Promise<unknown> => undefined),
  reports: [] as { message: string; where: string }[],
}));

vi.mock('expo-router', () => ({ router: { push: vi.fn() } }));
vi.mock('expo-device', () => ({
  get isDevice() {
    return native.isDevice;
  },
}));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));
vi.mock('expo-notifications', () => ({
  AndroidImportance: { DEFAULT: 3 },
  getPermissionsAsync: async () => ({ granted: native.granted }),
  requestPermissionsAsync: async () => ({ granted: native.granted }),
  setNotificationChannelAsync: async () => undefined,
  getExpoPushTokenAsync: (options: unknown) => {
    native.tokenAskedWith.push(options);

    return native.token(options);
  },
}));
vi.mock('@/lib/build-info', () => ({ pushProjectId: () => native.projectId }));
vi.mock('@/lib/diagnostics', () => ({
  reportProblem: (message: string, where: string) => native.reports.push({ message, where }),
}));
vi.mock('@/lib/api', async () => {
  class ApiError extends Error {
    constructor(public status: number, message: string, public code: string | null = null) {
      super(message);
    }
  }

  class NoAnswer extends Error {}

  return { api: native.server, ApiError, NoAnswer };
});
vi.mock('@/lib/live-finish', () => ({ writeStartedShift: vi.fn(async () => undefined) }));
vi.mock('@/store/autostart', () => ({ useAutoStart: { getState: () => ({ markFired: vi.fn() }) } }));
vi.mock('@/store/live', () => ({ liveFrom: vi.fn(), useLive: { getState: () => ({ live: null }) } }));

beforeEach(() => {
  vi.resetModules();
  native.isDevice = true;
  native.projectId = 'project-1';
  native.granted = true;
  native.token = async () => ({ data: 'ExponentPushToken[abc]' });
  native.tokenAskedWith.length = 0;
  native.server.mockReset();
  native.server.mockImplementation(async () => undefined);
  native.reports.length = 0;
});

const load = async () => import('@/lib/notifications');

describe('registering a phone for pushes', () => {
  it('names the EAS project, hands the token to the server and says it is registered', async () => {
    const { registerForPush, usePush } = await load();

    expect(await registerForPush('uk')).toBe('ExponentPushToken[abc]');

    expect(native.tokenAskedWith).toEqual([{ projectId: 'project-1' }]);
    expect(native.server).toHaveBeenCalledWith(
      '/shifter/v1/push/device',
      expect.objectContaining({ method: 'POST', body: expect.objectContaining({ token: 'ExponentPushToken[abc]', language: 'uk' }) }),
    );
    expect(usePush.getState().push).toEqual({ kind: 'registered', token: 'ExponentPushToken[abc]' });
    expect(native.reports).toEqual([]);
  });

  it('says the build has no push set up, and tells the server once, when it was made without an EAS project', async () => {
    native.projectId = null;

    const { registerForPush, usePush } = await load();

    expect(await registerForPush('ru')).toBeNull();
    expect(await registerForPush('ru')).toBeNull();

    expect(native.tokenAskedWith).toEqual([]);
    expect(usePush.getState().push).toEqual({ kind: 'unconfigured' });
    expect(native.reports).toHaveLength(1);
    expect(native.reports[0].message).toContain('EAS project');
  });

  it('keeps the code the system failed with, for the screen and for the server', async () => {
    native.token = async () => {
      throw Object.assign(new Error('Fetching the token failed'), { code: 'E_REGISTRATION_FAILED' });
    };

    const { registerForPush, usePush } = await load();

    expect(await registerForPush('ru')).toBeNull();

    expect(usePush.getState().push).toEqual({ kind: 'failed', reason: 'E_REGISTRATION_FAILED' });
    expect(native.reports).toEqual([{ message: 'Push registration failed: E_REGISTRATION_FAILED', where: '/push' }]);
    expect(native.server).not.toHaveBeenCalled();
  });

  it('says the server refused, and reports it, when the token did not get onto the server', async () => {
    const { ApiError } = await import('@/lib/api');

    native.server.mockImplementation(async () => {
      throw new ApiError(400, 'Not a push token', 'push.token');
    });

    const { registerForPush, usePush } = await load();

    expect(await registerForPush('ru')).toBeNull();

    expect(usePush.getState().push).toEqual({ kind: 'failed', reason: 'push.token' });
    expect(native.reports).toEqual([{ message: 'Push device refused: push.token', where: '/push' }]);
  });

  it('says there was no network, and reports nothing, when the server could not be reached', async () => {
    const { NoAnswer } = await import('@/lib/api');

    native.server.mockImplementation(async () => {
      throw new NoAnswer('offline');
    });

    const { registerForPush, usePush } = await load();

    expect(await registerForPush('ru')).toBeNull();

    expect(usePush.getState().push).toEqual({ kind: 'failed', reason: 'offline' });
    expect(native.reports).toEqual([]);
  });

  it('can be tried again from the screen, and then registers', async () => {
    let attempts = 0;

    native.token = async () => {
      attempts += 1;

      if (attempts === 1) throw Object.assign(new Error('no'), { code: 'E_REGISTRATION_FAILED' });

      return { data: 'ExponentPushToken[abc]' };
    };

    const { registerForPush, usePush } = await load();

    await registerForPush('ru');
    expect(usePush.getState().push.kind).toBe('failed');

    await registerForPush('ru');
    expect(usePush.getState().push).toEqual({ kind: 'registered', token: 'ExponentPushToken[abc]' });
  });

  it('says notifications are off for the app, and reports nothing, where the person said no', async () => {
    native.granted = false;

    const { registerForPush, usePush } = await load();

    expect(await registerForPush('ru')).toBeNull();
    expect(usePush.getState().push).toEqual({ kind: 'denied' });
    expect(native.reports).toEqual([]);
  });

  it('says it is a simulator on a simulator, and asks nothing', async () => {
    native.isDevice = false;

    const { registerForPush, usePush } = await load();

    expect(await registerForPush('ru')).toBeNull();
    expect(usePush.getState().push).toEqual({ kind: 'simulator' });
    expect(native.tokenAskedWith).toEqual([]);
  });
});

describe('the language pushes come in', () => {
  it('follows a language chosen in settings at once, for the token already registered', async () => {
    const { followLanguage, registerForPush } = await load();
    const { useLang } = await import('@/lib/i18n');

    useLang.getState().choose('ru');
    const stop = followLanguage();

    await registerForPush('ru');
    native.server.mockClear();

    useLang.getState().choose('uk');
    await Promise.resolve();

    expect(native.server).toHaveBeenCalledTimes(1);
    expect(native.server).toHaveBeenCalledWith('/shifter/v1/push/device', {
      method: 'POST',
      body: { token: 'ExponentPushToken[abc]', language: 'uk' },
    });

    stop();
    useLang.getState().choose('ru');

    expect(native.server).toHaveBeenCalledTimes(1);
  });

  it('sends a language chosen while the registration was on its way, once it lands', async () => {
    const { followLanguage, registerForPush } = await load();
    const { useLang } = await import('@/lib/i18n');

    useLang.getState().choose('ru');
    const stop = followLanguage();

    let land: () => void = () => undefined;

    native.server.mockImplementationOnce(() => new Promise<undefined>((resolve) => (land = () => resolve(undefined))));

    const registering = registerForPush('ru');

    // Still on its way: the server holds no row to change yet.
    await vi.waitFor(() => expect(native.server).toHaveBeenCalledTimes(1));
    useLang.getState().choose('uk');
    expect(native.server).toHaveBeenCalledTimes(1);

    land();
    await registering;

    expect(native.server).toHaveBeenLastCalledWith('/shifter/v1/push/device', {
      method: 'POST',
      body: { token: 'ExponentPushToken[abc]', language: 'uk' },
    });
    stop();
  });

  it('leaves a phone whose registration did not go through to the next one', async () => {
    const { NoAnswer } = await import('@/lib/api');
    const { followLanguage, registerForPush } = await load();
    const { useLang } = await import('@/lib/i18n');

    native.server.mockImplementationOnce(async () => {
      throw new NoAnswer('offline');
    });

    useLang.getState().choose('ru');
    const stop = followLanguage();

    await registerForPush('ru');
    native.server.mockClear();
    useLang.getState().choose('uk');

    expect(native.server).not.toHaveBeenCalled();
    stop();
  });

  it('asks nothing of the server while the phone has no token, or when the language did not change', async () => {
    const { followLanguage } = await load();
    const { useLang } = await import('@/lib/i18n');

    useLang.getState().choose('ru');
    const stop = followLanguage();

    useLang.getState().choose('uk');
    useLang.getState().choose('uk');

    expect(native.server).not.toHaveBeenCalled();
    stop();
  });
});
