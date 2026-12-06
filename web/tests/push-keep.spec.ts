import { beforeEach, describe, expect, it, vi } from 'vitest';

import { HttpError, api } from '@/lib/api/http';
import { keepPush, pushRefusalKnown, syncPush } from '@/lib/push';
import { DEFAULT_SETTINGS, Settings } from '@/lib/settings/settings';

/**
 * The browser's push subscription against the server's list.
 *
 * The server drops a subscription the push service no longer knows, and the
 * browser goes on holding it: the settings said «subscribed» and nothing came
 * until somebody happened to open them. Now the app asks on start and, where
 * the server has forgotten it, subscribes again by itself.
 */

vi.mock('@/lib/api/http', async (original) => ({
  ...(await original<typeof import('@/lib/api/http')>()),
  api: vi.fn(),
}));

const call = vi.mocked(api);

const KEY = 'BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM';

interface Held {
  endpoint: string;
  unsubscribe: ReturnType<typeof vi.fn>;
  toJSON: () => { keys: Record<string, string> };
}

const held = (endpoint: string): Held => ({
  endpoint,
  unsubscribe: vi.fn(async () => {
    if (current?.endpoint === endpoint) current = null;

    return true;
  }),
  toJSON: () => ({ keys: { p256dh: KEY, auth: 'tBHItJI5svbpez7KI4CCXg' } }),
});

let current: Held | null;
let issued: number;
let permission: NotificationPermission;
let serverKnows: Set<string>;
let refuse: boolean;

const subscribe = vi.fn(async () => {
  issued += 1;
  current = held(`https://fcm.googleapis.com/fcm/send/fresh-${issued}`);

  return current;
});

const registration = {
  pushManager: {
    getSubscription: async () => current,
    subscribe,
  },
};

const wanting: Settings = { ...DEFAULT_SETTINGS, notifyTomorrow: true };

/** The requests made, as method and path. */
const asked = () => call.mock.calls.map(([path, options]) => `${(options as { method?: string } | undefined)?.method ?? 'GET'} ${path}`);

/** The body of the PUT that stored a subscription. */
const stored = () =>
  call.mock.calls.filter(([, options]) => (options as { method?: string } | undefined)?.method === 'PUT').map(([, options]) => (options as { body: { endpoint: string } }).body.endpoint);

beforeEach(() => {
  vi.clearAllMocks();

  current = held('https://fcm.googleapis.com/fcm/send/old');
  issued = 0;
  permission = 'granted';
  serverKnows = new Set();
  refuse = false;

  const kept = new Map<string, string>();

  vi.stubGlobal('localStorage', {
    getItem: (key: string) => kept.get(key) ?? null,
    setItem: (key: string, value: string) => void kept.set(key, value),
    removeItem: (key: string) => void kept.delete(key),
  });
  vi.stubGlobal('window', { PushManager: class {}, Notification: class {} });
  vi.stubGlobal('Notification', {
    get permission() {
      return permission;
    },
    requestPermission: async () => permission,
  });
  vi.stubGlobal('navigator', {
    serviceWorker: {
      getRegistration: async () => registration,
      register: async () => registration,
      ready: Promise.resolve(registration),
    },
  });

  call.mockImplementation(async (path: string, options?: { method?: string; body?: unknown }) => {
    if (path.endsWith('/public-key')) return { key: 'BEl62iUYgUivxIkv69yViEuiBIa-Ib9-SkvMeAtA3LFgDzkrxZJjSgSnfckjBJuBkr3qBUYIHBQFLXYp5Nksh8U' };

    if (path.endsWith('/subscription/check')) return { kept: serverKnows.has((options!.body as { endpoint: string }).endpoint) };

    if (path.endsWith('/subscription') && options?.method === 'PUT') {
      if (refuse) throw new HttpError(400, 'That is not a browser push address.');

      serverKnows.add((options.body as { endpoint: string }).endpoint);

      return undefined;
    }

    throw new Error(`unexpected ${path}`);
  });
});

describe('on start, a subscription the browser holds', () => {
  it('is left alone while the server still sends to it', async () => {
    serverKnows.add(current!.endpoint);

    await expect(keepPush(wanting)).resolves.toBe('on');

    expect(asked()).toEqual(['POST /shifter/v1/push/subscription/check']);
    expect(subscribe).not.toHaveBeenCalled();
  });

  it('is given up and taken out anew when the server has dropped it', async () => {
    const old = current!;

    await expect(keepPush(wanting)).resolves.toBe('on');

    expect(old.unsubscribe).toHaveBeenCalledOnce();
    expect(subscribe).toHaveBeenCalledOnce();
    expect(stored()).toEqual(['https://fcm.googleapis.com/fcm/send/fresh-1']);
    expect(serverKnows.has('https://fcm.googleapis.com/fcm/send/fresh-1')).toBe(true);
  });

  it('comes back as refused, to be said in words, when the server turns the new one down', async () => {
    refuse = true;

    await expect(keepPush(wanting)).resolves.toBe('refused');
  });

  it('is not asked about again after a refusal, and the refusal is said once', async () => {
    refuse = true;

    expect(pushRefusalKnown()).toBe(false);
    await expect(keepPush(wanting)).resolves.toBe('refused');
    expect(pushRefusalKnown()).toBe(true);

    call.mockClear();
    subscribe.mockClear();

    // The next start: the same refused address, so no new one is made for the same no.
    await expect(keepPush(wanting)).resolves.toBe('refused');

    expect(call).not.toHaveBeenCalled();
    expect(subscribe).not.toHaveBeenCalled();

    // Sent again from the settings and taken this time: the refusal is gone.
    refuse = false;

    await expect(syncPush(wanting)).resolves.toBe('on');
    expect(pushRefusalKnown()).toBe(false);
  });

  it('is kept when the key for a new one cannot be had, rather than given up for nothing', async () => {
    const old = current!;

    call.mockImplementation(async (path: string) => {
      if (path.endsWith('/subscription/check')) return { kept: false };

      throw new TypeError('Failed to fetch');
    });

    await expect(keepPush(wanting)).rejects.toBeInstanceOf(TypeError);

    expect(old.unsubscribe).not.toHaveBeenCalled();
    expect(current).toBe(old);
  });

  it('is renewed on the next start when the renewal was cut short after the old one went', async () => {
    subscribe.mockRejectedValueOnce(new Error('push service unavailable'));

    await expect(keepPush(wanting)).rejects.toThrow('push service unavailable');
    expect(current).toBeNull();

    await expect(keepPush(wanting)).resolves.toBe('on');

    expect(stored()).toEqual(['https://fcm.googleapis.com/fcm/send/fresh-1']);

    // And once it is done, a browser with nothing is left alone again.
    current = null;
    call.mockClear();

    await expect(keepPush(wanting)).resolves.toBe('off');
    expect(call).not.toHaveBeenCalled();
  });

  it('is left alone where the server sends no notifications at all', async () => {
    call.mockImplementation(async () => {
      throw new HttpError(404, 'Not Found');
    });

    await expect(keepPush(wanting)).resolves.toBe('off');

    expect(current!.unsubscribe).not.toHaveBeenCalled();
  });

  it('is not touched when the network is gone: the next start asks again', async () => {
    call.mockRejectedValue(new TypeError('Failed to fetch'));

    await expect(keepPush(wanting)).rejects.toBeInstanceOf(TypeError);

    expect(current!.unsubscribe).not.toHaveBeenCalled();
  });
});

describe('on start, nothing is subscribed', () => {
  it('where the browser holds no subscription: that is asked for in the settings', async () => {
    current = null;

    await expect(keepPush(wanting)).resolves.toBe('off');

    expect(call).not.toHaveBeenCalled();
    expect(subscribe).not.toHaveBeenCalled();
  });

  it('where the person has not allowed notifications, or has blocked them', async () => {
    permission = 'default';
    await expect(keepPush(wanting)).resolves.toBe('off');

    permission = 'denied';
    await expect(keepPush(wanting)).resolves.toBe('denied');

    expect(call).not.toHaveBeenCalled();
  });

  it('where every kind of notification is switched off', async () => {
    const none: Settings = {
      ...DEFAULT_SETTINGS,
      notifyTomorrow: false,
      notifyUnclosed: false,
      notifyPayday: false,
      notifyDigest: false,
      notifyOvertime: false,
    };

    await expect(keepPush(none)).resolves.toBe('off');

    expect(call).not.toHaveBeenCalled();
  });
});

describe('turning notifications on in the settings', () => {
  it('says a refusal instead of throwing it at nobody', async () => {
    refuse = true;

    await expect(syncPush(wanting)).resolves.toBe('refused');
  });

  it('still throws what is not a refusal', async () => {
    call.mockImplementation(async (path: string) => {
      if (path.endsWith('/public-key')) return { key: KEY };

      throw new HttpError(503, 'Unavailable');
    });

    await expect(syncPush(wanting)).rejects.toBeInstanceOf(HttpError);
  });
});
