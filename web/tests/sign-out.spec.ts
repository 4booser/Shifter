import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { AUTH_PATHS } from '@/lib/auth/session';

/*
 * Signing out, here or everywhere, leaves nothing of the person in the
 * browser: not the bank token or its statements, not the offline copy of
 * their answers, not their reminders. The reminders go first, while the
 * session can still ask the server to forget this browser.
 */

const steps = vi.hoisted(() => [] as string[]);

vi.mock('@/lib/push', () => ({
  disablePush: vi.fn(async () => {
    steps.push('push');
  }),
}));

const SESSION = { access_token: 'access', refresh_token: 'refresh', expires_at: '2026-12-03T10:00:00Z' };

function storage(entries: Record<string, string>): Storage {
  const held = new Map(Object.entries(entries));

  return {
    getItem: (key: string) => held.get(key) ?? null,
    setItem: (key: string, value: string) => void held.set(key, value),
    removeItem: (key: string) => void held.delete(key),
    key: (index: number) => [...held.keys()][index] ?? null,
    get length() {
      return held.size;
    },
  } as unknown as Storage;
}

const PERSONAL = {
  'shifter.mono.token': 'token',
  'shifter.mono.setup': '{}',
  'shifter.mono.cache': '{}',
  'shifter.bank.lock': 'on',
  'shifter.bank.opened': '1',
  'shifter.liveShift': '{}',
  'shifter.break': '{}',
  'shifter.break.timed': '{}',
  'shifter.achievements': '[]',
  'shifter.cheer.2026-11-01': '1',
};

const BROWSER = { 'shifter.settings': '{"language":"uk"}', 'shifter.tour.v1': 'seen' };

let unsubscribe: ReturnType<typeof vi.fn>;
let deleted: string[];

beforeEach(() => {
  steps.length = 0;
  deleted = [];
  unsubscribe = vi.fn(async () => true);

  vi.stubGlobal('localStorage', storage({ ...PERSONAL, ...BROWSER, 'shifter.session': JSON.stringify(SESSION) }));
  vi.stubGlobal('sessionStorage', storage({ 'shifter.mono.demo': '1' }));
  vi.stubGlobal('location', { pathname: '/dashboard', origin: 'https://example.test', assign: vi.fn() });
  vi.stubGlobal('navigator', {
    onLine: true,
    serviceWorker: { getRegistration: async () => ({ pushManager: { getSubscription: async () => ({ unsubscribe }) } }) },
  });
  vi.stubGlobal('caches', {
    keys: async () => ['shifter-data-x1', 'shifter-shell-x1'],
    delete: async (name: string) => {
      deleted.push(name);

      return true;
    },
  });
  vi.stubGlobal(
    'fetch',
    vi.fn(async (path: string) => {
      steps.push(path);

      return new Response(JSON.stringify({ revoked: 1 }), { status: 200 });
    }),
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
});

async function auth() {
  vi.resetModules();

  return (await import('@/lib/api/auth')).authApi;
}

const leftOf = (store: Storage) => {
  const keys: string[] = [];

  for (let index = 0; index < store.length; index += 1) keys.push(store.key(index)!);

  return keys.sort();
};

describe.each([
  ['here', AUTH_PATHS.logout, (api: Awaited<ReturnType<typeof auth>>) => api.logout()],
  ['everywhere', AUTH_PATHS.logoutEverywhere, (api: Awaited<ReturnType<typeof auth>>) => api.logoutEverywhere()],
])('signing out %s', (_where, path, signOut) => {
  it('leaves only what belongs to the browser', async () => {
    await signOut(await auth());

    expect(leftOf(localStorage)).toEqual(Object.keys(BROWSER).sort());
    expect(leftOf(sessionStorage)).toEqual([]);
    expect(deleted).toEqual(['shifter-data-x1']);
    expect(unsubscribe).toHaveBeenCalled();
  });

  it('takes the reminders off the server before the session ends', async () => {
    await signOut(await auth());

    expect(steps.slice(0, 2)).toEqual(['push', path]);
  });
});

describe('signing out without the days still waiting', () => {
  it('takes them while the session still says whose they are', async () => {
    const api = await auth();
    let signedIn: boolean | null = null;

    await api.logout(async () => {
      signedIn = localStorage.getItem('shifter.session') !== null;
    });

    expect(signedIn).toBe(true);
    expect(localStorage.getItem('shifter.session')).toBeNull();
  });

  it('everywhere, with no server to tell, takes nothing and stays signed in', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        throw new TypeError('Failed to fetch');
      }),
    );

    const api = await auth();
    const letGo = vi.fn(async () => undefined);

    await expect(api.logoutEverywhere(letGo)).rejects.toBeDefined();
    expect(letGo).not.toHaveBeenCalled();
    expect(localStorage.getItem('shifter.session')).not.toBeNull();
    expect(localStorage.getItem('shifter.mono.token')).toBe('token');
  });
});
