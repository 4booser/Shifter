import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('expo-constants', () => ({ default: { expoConfig: { extra: {} } } }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));
vi.mock('expo-secure-store', () => ({
  getItem: () => null,
  setItem: () => undefined,
  getItemAsync: async () => null,
  setItemAsync: async () => undefined,
  deleteItemAsync: async () => undefined,
}));

/*
 * The request limit counts every request an account makes. A read it turns
 * away is asked again once, after the wait it named; a write never is, since
 * the outbox owns what happens to a refused write.
 */

const calls: { url: string; method: string }[] = [];
let replies: Response[] = [];

const refused = (retryAfter: string | null) =>
  new Response(JSON.stringify({ message: 'Too many attempts. Wait a moment and try again.' }), {
    status: 429,
    headers: retryAfter === null ? {} : { 'Retry-After': retryAfter },
  });

const ok = () => new Response(JSON.stringify({ ok: true }), { status: 200 });

const load = async () => {
  vi.resetModules();

  const module = await import('@/lib/api');

  await module.setSession({ access_token: 'access', refresh_token: 'refresh' });

  return module;
};

beforeEach(() => {
  calls.length = 0;
  replies = [];

  vi.stubGlobal('fetch', async (input: unknown, init?: { method?: string }) => {
    calls.push({ url: String(input), method: init?.method ?? 'GET' });

    return replies.shift() ?? ok();
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe('a read the request limit turned away', () => {
  it('is asked again exactly once, after the wait the server named', async () => {
    vi.useFakeTimers();
    replies = [refused('3'), ok()];

    const { api } = await load();
    const read = api('/shifter/v1/days?from=2026-12-01&to=2026-12-31');

    await vi.advanceTimersByTimeAsync(2_900);
    expect(calls).toHaveLength(1);

    await vi.advanceTimersByTimeAsync(200);
    await expect(read).resolves.toEqual({ ok: true });
    expect(calls).toHaveLength(2);
  });

  it('is not asked a third time when the second try is refused too', async () => {
    vi.useFakeTimers();
    replies = [refused('1'), refused('1'), ok()];

    const { api } = await load();
    const read = api('/shifter/v1/days').catch((error: unknown) => error);

    await vi.advanceTimersByTimeAsync(1_500);

    expect(await read).toMatchObject({ status: 429 });
    expect(calls).toHaveLength(2);
  });

  it('is not held for a wait longer than ten seconds', async () => {
    replies = [refused('3600'), ok()];

    const { api } = await load();

    await expect(api('/shifter/v1/assistant/report')).rejects.toMatchObject({ status: 429, retryAfter: 3600 });
    expect(calls).toHaveLength(1);
  });
});

describe('a write the request limit turned away', () => {
  it.each(['POST', 'PUT', 'DELETE'])('is not sent again by %s', async (method) => {
    replies = [refused('1'), ok()];

    const { api } = await load();

    await expect(api('/shifter/v1/days/2026-12-01', { method, body: {} })).rejects.toMatchObject({ status: 429 });
    expect(calls).toHaveLength(1);
  });
});
