import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { failureOf } from '@/lib/outbox';

vi.mock('expo-constants', () => ({ default: { expoConfig: { extra: {} } } }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));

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
  calls: [] as { url: string; authorization: string | null }[],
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
  module.setSession(SESSION);

  return { ...module, lost };
};

beforeEach(() => {
  server.calls = [];
  server.renewal = () => ({ status: 200, body: RENEWED });
  server.request = expired;

  vi.stubGlobal('fetch', async (input: unknown, init?: { headers?: Record<string, string> }) => {
    const url = String(input);
    const authorization = init?.headers?.Authorization ?? null;

    server.calls.push({ url, authorization });

    return answer(url.includes('/refresh') ? server.renewal() : server.request(authorization));
  });
});

afterEach(() => {
  vi.useRealTimers();
});

const renewals = () => server.calls.filter((call) => call.url.includes('/refresh')).length;

describe('a session that needs renewing', () => {
  it('is renewed once and the request sent again', async () => {
    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).resolves.toEqual({ ok: true });

    expect(getSession()).toEqual(RENEWED);
    expect(lost).not.toHaveBeenCalled();
    expect(server.calls.filter((call) => call.url.includes('/refresh'))).toHaveLength(1);
  });

  it('ends when the server refuses what it was renewed with', async () => {
    server.renewal = () => ({ status: 401, body: { message: 'Unauthorized' } });

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 401 });

    expect(getSession()).toBeNull();
    expect(lost).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['asks for a pause', 429],
    ['gave up waiting for the request', 408],
    ['could not be reached behind its proxy', 502],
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
  it.each([500, 504])('ends when the server answers %i to the renewal', async (status) => {
    server.renewal = () => ({ status, body: { message: 'Broken.' } });

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 401 });

    expect(getSession()).toBeNull();
    expect(lost).toHaveBeenCalledTimes(1);
    expect(renewals()).toBe(1);
  });

  it('ends when the renewal is not answered at all, and the token is not offered again', async () => {
    server.renewal = () => new TypeError('Network request failed');

    const { api, getSession, lost } = await load();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({ status: 401 });

    expect(getSession()).toBeNull();
    expect(lost).toHaveBeenCalledTimes(1);

    // Whatever asks next has no session to renew.
    await expect(api('/shifter/v1/account')).rejects.toMatchObject({ status: 401 });
    expect(renewals()).toBe(1);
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

    refused({ 'Retry-After': '10' });

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({
      message: 'Слишком много запросов. Подождите немного и попробуйте снова.',
    });

    refused();

    await expect(api('/shifter/v1/days')).rejects.toMatchObject({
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
