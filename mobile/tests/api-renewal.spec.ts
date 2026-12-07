import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { AUTH_PATHS } from '@/lib/auth-session';
import { failureOf } from '@/lib/outbox';

vi.mock('expo-constants', () => ({ default: { expoConfig: { extra: {} } } }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));

/** The keychain, as far as the session is kept in it. */
const keychain = vi.hoisted(() => ({ saved: [] as (string | null)[] }));

vi.mock('expo-secure-store', () => ({
  getItem: () => null,
  setItem: () => undefined,
  getItemAsync: async () => null,
  setItemAsync: async (_key: string, value: string) => {
    // A keychain write takes a moment; whatever goes next has to wait for it.
    for (let hop = 0; hop < 50; hop += 1) await Promise.resolve();
    keychain.saved.push(value);
  },
  deleteItemAsync: async () => {
    keychain.saved.push(null);
  },
}));

type Reply = { status: number; body?: unknown; headers?: Record<string, string> } | Error;

const SESSION = { access_token: 'old-access', refresh_token: 'old-refresh' };
const RENEWED = { access_token: 'new-access', refresh_token: 'new-refresh' };

/** Only the renewed token is let in, which is what an expired one looks like from here. */
const expired = (authorization: string | null): Reply =>
  authorization === `Bearer ${RENEWED.access_token}`
    ? { status: 200, body: { ok: true } }
    : { status: 401, body: { message: 'Unauthorized' } };

/** What the server says to each call, renewal apart from everything else. */
const server = {
  calls: [] as { url: string; authorization: string | null; body?: string }[],
  renewal: (() => ({ status: 200, body: RENEWED })) as () => Reply,
  request: expired as (authorization: string | null) => Reply,
};

const answer = (reply: Reply): Response => {
  if (reply instanceof Error) throw reply;

  return new Response(reply.body === undefined ? null : JSON.stringify(reply.body), {
    status: reply.status,
    headers: reply.headers,
  });
};

const load = async () => {
  vi.resetModules();

  const module = await import('@/lib/api');
  const lost = vi.fn();

  module.onAuthLost(lost);
  await module.setSession(SESSION);

  return { ...module, lost };
};

beforeEach(() => {
  keychain.saved = [];
  server.calls = [];
  server.renewal = () => ({ status: 200, body: RENEWED });
  server.request = expired;

  vi.stubGlobal('fetch', async (input: unknown, init?: { headers?: Record<string, string>; body?: unknown }) => {
    const url = String(input);
    const authorization = init?.headers?.Authorization ?? null;

    server.calls.push({ url, authorization, body: typeof init?.body === 'string' ? init.body : undefined });

    return answer(url.includes('/refresh') ? server.renewal() : server.request(authorization));
  });
});

afterEach(() => {
  vi.useRealTimers();
});

const renewals = () => server.calls.filter((call) => call.url.includes('/refresh')).length;

describe('where and how a session is renewed', () => {
  it('asks the address the server renews at, and keeps the new pair before going again', async () => {
    const kept: (string | null)[][] = [];

    server.request = (authorization) => {
      kept.push([...keychain.saved]);

      return expired(authorization);
    };

    const { api, API_BASE, getSession } = await load();

    keychain.saved = [];
    kept.length = 0;

    await expect(api('/shifter/v1/days')).resolves.toEqual({ ok: true });

    const renewal = server.calls.find((call) => call.url.includes('refresh'));

    expect(renewal?.url).toBe(`${API_BASE}/shifter/v1/auth/refresh`);
    expect(AUTH_PATHS.refresh).toBe('/shifter/v1/auth/refresh');

    // The second try of the request found the renewed pair already in the keychain.
    expect(kept[1]).toEqual([JSON.stringify(RENEWED)]);
    expect(getSession()).toEqual(RENEWED);
  });

  it('does not renew again for a request that went out before the last renewal and came back late', async () => {
    let release: () => void = () => undefined;
    const late = new Promise<void>((resolve) => (release = resolve));

    const { api } = await load();

    // The first request is held on the way back; the second one renews.
    let first = true;

    vi.stubGlobal('fetch', async (input: unknown, init?: { headers?: Record<string, string> }) => {
      const url = String(input);
      const authorization = init?.headers?.Authorization ?? null;

      server.calls.push({ url, authorization });

      if (url.includes('/refresh')) return answer(server.renewal());

      if (first && authorization === `Bearer ${SESSION.access_token}`) {
        first = false;
        await late;
      }

      return answer(expired(authorization));
    });

    const slow = api('/shifter/v1/days');

    await expect(api('/shifter/v1/account')).resolves.toEqual({ ok: true });

    release();

    await expect(slow).resolves.toEqual({ ok: true });
    expect(renewals()).toBe(1);
  });
});

describe('a session that needs renewing', () => {
  it('is renewed once and the request sent again', async () => {
    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).resolves.toEqual({ ok: true });

    expect(getSession()).toEqual(RENEWED);
    expect(lost).not.toHaveBeenCalled();
    expect(server.calls.filter((call) => call.url.includes('/refresh'))).toHaveLength(1);
  });

  it.each([401, 400])('ends when the server refuses what it was renewed with: %i', async (status) => {
    server.renewal = () => ({ status, body: { message: 'Unauthorized' } });

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 401 });

    expect(getSession()).toBeNull();
    expect(lost).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['asks for a pause', 429],
    ['gave up waiting for the request', 408],
    ['is not taking requests', 503],
  ])('stays when the server %s', async (_what, status) => {
    server.renewal = () => ({ status, body: { message: 'Not now.' }, headers: { 'Retry-After': '30' } });

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status, retryAfter: 30 });

    expect(getSession()).toEqual(SESSION);
    expect(lost).not.toHaveBeenCalled();
  });

  // The refresh token may have been spent before the answer went wrong, and
  // nothing here can tell. Kept, it would be offered a second time.
  it.each([500, 502, 504])('ends when the server answers %i to the renewal', async (status) => {
    server.renewal = () => ({ status, body: { message: 'Broken.' } });

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 401 });

    expect(getSession()).toBeNull();
    expect(lost).toHaveBeenCalledTimes(1);
    expect(renewals()).toBe(1);
  });

  it('keeps the session when the renewal is not answered twice in a row', async () => {
    server.renewal = () => new TypeError('Network request failed');

    const { api, getSession, lost } = await load();
    const caught = await api('/shifter/v1/day/2026-01-05', { method: 'PUT', body: {} }).catch((error: unknown) => error);

    // Offered twice, at once, and then left for when the network is back.
    expect(renewals()).toBe(2);
    expect(getSession()).toEqual(SESSION);
    expect(lost).not.toHaveBeenCalled();
    expect(failureOf(caught)).toBe('offline');
  });

  it('renews on the second offer when the first was not answered', async () => {
    const replies = [() => new TypeError('Network request failed'), () => ({ status: 200, body: RENEWED })];

    server.renewal = () => replies.shift()!();

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).resolves.toBeDefined();
    expect(renewals()).toBe(2);
    expect(getSession()).toEqual(RENEWED);
    expect(lost).not.toHaveBeenCalled();
  });

  it('names every offer of one token with one attempt, and a new token with another', async () => {
    const replies = [
      () => new TypeError('Network request failed'),
      () => new TypeError('Network request failed'),
      () => ({ status: 200, body: RENEWED }),
      () => ({ status: 200, body: { access_token: 'third-access', refresh_token: 'third-refresh' } }),
    ];

    server.renewal = () => replies.shift()!();

    const { api } = await load();
    const offers = () =>
      server.calls
        .filter((call) => call.url.includes('/refresh'))
        .map((call) => JSON.parse(call.body ?? '{}') as { refresh_token?: string; attempt?: string });

    await api('/shifter/v1/days').catch(() => undefined);

    const [first, second] = offers();

    // The server knows the second for the phone asking again, however late
    // it gets there, only by the attempt the first one spent the token under.
    expect(first.refresh_token).toBe(SESSION.refresh_token);
    expect(second.refresh_token).toBe(SESSION.refresh_token);
    expect(first.attempt).toMatch(/^[0-9a-f-]{36}$/);
    expect(second.attempt).toBe(first.attempt);

    // Both went unanswered, and either may have spent the token: the next
    // renewal offers it under the same attempt, or a late one would read as
    // somebody else's.
    await api('/shifter/v1/days');

    expect(offers()[2]).toEqual({ refresh_token: SESSION.refresh_token, attempt: first.attempt });

    // The token it got is a new one, and is offered under a new attempt.
    server.request = () => ({ status: 401, body: { message: 'Unauthorized' } });
    await api('/shifter/v1/days').catch(() => undefined);

    expect(offers()[3].refresh_token).toBe(RENEWED.refresh_token);
    expect(offers()[3].attempt).toMatch(/^[0-9a-f-]{36}$/);
    expect(offers()[3].attempt).not.toBe(first.attempt);
  });

  it('ends when the second offer is refused, the first having got through unanswered', async () => {
    const replies = [() => new TypeError('Network request failed'), () => ({ status: 401, body: {} })];

    server.renewal = () => replies.shift()!();

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 401 });
    expect(renewals()).toBe(2);
    expect(getSession()).toBeNull();
    expect(lost).toHaveBeenCalledTimes(1);
  });

  it('ends when the renewal is answered yes with something that cannot be read', async () => {
    vi.stubGlobal('fetch', async (input: unknown) =>
      String(input).includes('/refresh')
        ? new Response('{"access_token":"new-acc', { status: 200 })
        : answer({ status: 401, body: { message: 'Unauthorized' } }));

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 401 });

    expect(getSession()).toBeNull();
    expect(lost).toHaveBeenCalledTimes(1);
  });

  it('leaves a held write in the queue while renewal is paused', async () => {
    server.renewal = () => ({ status: 429, body: {}, headers: { 'Retry-After': '20' } });

    const { api } = await load();
    const caught = await api('/shifter/v1/day/2026-01-05', { method: 'PUT', body: {} }).catch((error: unknown) => error);

    expect(failureOf(caught)).toBe('offline');
  });

  it('is not asked for again until the wait the server named is over', async () => {
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    server.renewal = () => ({ status: 429, body: {}, headers: { 'Retry-After': '10' } });

    const { api, getSession } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 429 });
    await vi.advanceTimersByTimeAsync(1);

    // A screen that keeps asking does not turn each of its requests into
    // another renewal the server has already said no to.
    await expect(api('/shifter/v1/account')).rejects.toMatchObject({ status: 429, retryAfter: 10 });
    await expect(api('/shifter/v1/templates')).rejects.toMatchObject({ status: 429 });

    expect(renewals()).toBe(1);

    // The wait over, it asks again and carries on as if nothing had happened.
    server.renewal = () => ({ status: 200, body: RENEWED });
    await vi.advanceTimersByTimeAsync(10_000);

    await expect(api('/shifter/v1/days')).resolves.toEqual({ ok: true });

    expect(renewals()).toBe(2);
    expect(getSession()).toEqual(RENEWED);
  });

  it('does not wait longer than five minutes on the say-so of a header', async () => {
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    server.renewal = () => ({ status: 429, body: {}, headers: { 'Retry-After': '86400' } });

    const { api } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 429 });

    server.renewal = () => ({ status: 200, body: RENEWED });
    await vi.advanceTimersByTimeAsync(300_001);

    await expect(api('/shifter/v1/days')).resolves.toEqual({ ok: true });
    expect(renewals()).toBe(2);
  });

  it('forgets the wait when somebody signs in afresh', async () => {
    server.renewal = () => ({ status: 429, body: {}, headers: { 'Retry-After': '120' } });

    const { api, setSession } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 429 });

    setSession(SESSION);
    server.renewal = () => ({ status: 200, body: RENEWED });

    await expect(api('/shifter/v1/days')).resolves.toEqual({ ok: true });
    expect(renewals()).toBe(2);
  });

  it('is the same for a file being sent', async () => {
    // No wait named, so the next one asks again straight away.
    server.renewal = () => ({ status: 429, body: {} });

    const { upload, getSession, lost } = await load();

    await expect(upload('/shifter/v1/import/receipt', new FormData())).rejects.toMatchObject({ status: 429 });

    expect(getSession()).toEqual(SESSION);
    expect(lost).not.toHaveBeenCalled();

    server.renewal = () => ({ status: 401, body: {} });

    await expect(upload('/shifter/v1/import/receipt', new FormData())).rejects.toMatchObject({ status: 401 });

    expect(getSession()).toBeNull();
    expect(lost).toHaveBeenCalledTimes(1);
  });

  it('is asked for once however many requests are waiting on it', async () => {
    const { api } = await load();

    await Promise.all([api('/shifter/v1/days'), api('/shifter/v1/account'), api('/shifter/v1/templates')]);

    expect(renewals()).toBe(1);
  });
});

describe('a request refused by a limit', () => {
  const refused = (headers?: Record<string, string>) => {
    server.request = () => ({
      status: 429,
      body: { status: 429, error: 'TooManyRequests', message: 'Too many attempts. Wait a moment and try again.' },
      headers,
    });
  };

  it('is worded in the reader’s language, with the wait where it is a long one', async () => {
    refused({ 'Retry-After': '1740' });

    const { api } = await load();

    await expect(api('/shifter/v1/assistant/ask', { body: {} })).rejects.toMatchObject({
      status: 429,
      retryAfter: 1740,
      message: 'Слишком много запросов. Попробуйте через 29 мин.',
    });
  });

  it('says to wait a moment where the wait is a short one or was not named', async () => {
    const { api } = await load();

    // A write, which is never tried again, so the refusal reaches the reader at once.
    refused({ 'Retry-After': '10' });

    await expect(api('/shifter/v1/goals', { body: {} })).rejects.toMatchObject({
      message: 'Слишком много запросов. Подождите немного и попробуйте снова.',
    });

    refused();

    await expect(api('/shifter/v1/goals', { body: {} })).rejects.toMatchObject({
      message: 'Слишком много запросов. Подождите немного и попробуйте снова.',
    });
  });

  it('keeps the words the server chose for a lock on the door', async () => {
    server.request = () => ({
      status: 429,
      body: { code: 'auth.locked', message: 'Locked.' },
      headers: { 'Retry-After': '900' },
    });

    const { api } = await load();

    await expect(api('/shifter/v1/auth/user/login', { body: {} })).rejects.toMatchObject({
      code: 'auth.locked',
      message: 'Слишком много попыток. Дверь закрыта, попробуйте через 15 мин.',
    });
  });
});
