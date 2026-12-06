import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * «Посмотреть на примере» on the phone. The web lets anybody look at a filled
 * account without signing up; the phone's sign-in screen had no such door, and
 * somebody arriving from a store had to make an account to see anything.
 */

const disk = vi.hoisted(() => new Map<string, string>());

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
vi.mock('react-native', () => ({ Platform: { OS: 'ios' }, Alert: { alert: () => undefined } }));
vi.mock('@/lib/notifications', () => ({ phoneToken: async () => null }));
vi.mock('@/lib/wage-watch', () => ({ watchForWage: vi.fn(async () => undefined) }));
vi.mock('@/lib/live-activity', () => ({ hideShift: vi.fn(async () => undefined) }));
vi.mock('@/lib/use-widget', () => ({ forgetWidget: vi.fn(() => undefined) }));
vi.mock('@/lib/roster-api', () => ({ rosterSavers: { forgetAll: () => undefined } }));

const DEMO = { access_token: 'a.e30.sig', refresh_token: 'refresh-demo', is_demo: true };

const server = { calls: [] as { url: string; method?: string }[], limited: false };

beforeEach(() => {
  vi.resetModules();
  disk.clear();
  server.calls = [];
  server.limited = false;

  vi.stubGlobal('fetch', async (input: unknown, init?: { method?: string }) => {
    const url = String(input);

    server.calls.push({ url, method: init?.method });

    if (url.endsWith('/shifter/v1/demo')) {
      return server.limited
        ? new Response(JSON.stringify({ message: 'Too many demonstration accounts', code: 'auth.locked' }), {
            status: 429,
            headers: { 'Retry-After': '900' },
          })
        : new Response(JSON.stringify(DEMO), { status: 200 });
    }

    return new Response('{}', { status: 200 });
  });
});

describe('the example account', () => {
  it('is asked for at the address the server answers', async () => {
    const { DEMO_PATH } = await import('@/lib/demo');
    const controller = readFileSync(
      join(import.meta.dirname, '..', '..', 'server', 'src', 'Api', 'Controllers', 'DemoController.cs'),
      'utf8',
    );

    expect(controller).toContain(`[Route("${DEMO_PATH.slice(1)}")]`);
    expect(controller).toMatch(/\[HttpPost\]\s*public async/);
  });

  it('opens with one press and stays the session', async () => {
    const { useSession } = await import('@/store/session');
    const { getSession } = await import('@/lib/api');

    await useSession.getState().hydrate();
    await useSession.getState().demo();

    const asked = server.calls.find((call) => call.url.endsWith('/shifter/v1/demo'));

    expect(asked?.method).toBe('POST');
    expect(useSession.getState().session?.refresh_token).toBe('refresh-demo');
    expect(getSession()?.refresh_token).toBe('refresh-demo');
  });

  it('says how long to wait once the address has opened its share', async () => {
    const { useSession } = await import('@/store/session');
    const { demoRefusal } = await import('@/lib/demo');

    server.limited = true;
    await useSession.getState().hydrate();

    const caught = await useSession.getState().demo().catch((error: unknown) => error);

    // Not the sign-in lock's sentence about a password tried too often.
    expect(demoRefusal(caught)).toBe(
      'С этого адреса примеров уже открыли много. Новый откроется через 15 мин.',
    );
    expect(useSession.getState().session).toBeNull();
  });
});
