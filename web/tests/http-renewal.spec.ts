import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * A session renews itself: a request answered 401 asks for a new token and
 * goes again. What these hold is what happens when the renewal is not
 * answered yes. Being told to wait, or stopped at the proxy, says nothing
 * about the token, and signing somebody out for it throws away whatever they
 * had on the screen. An answer that leaves it unknown whether the token was
 * spent still ends the session: a refresh token works once, and offering a
 * spent one again signs the account out on every device.
 */

const SESSION = { access_token: 'old-access', refresh_token: 'old-refresh', expires_at: '2026-12-03T10:00:00Z' };
const RENEWED = { access_token: 'new-access', refresh_token: 'new-refresh', expires_at: '2026-12-03T10:15:00Z' };

/** A browser's storage, as far as the client uses it. */
function storage(): Storage {
  const held = new Map<string, string>();

  return {
    getItem: (key: string) => held.get(key) ?? null,
    setItem: (key: string, value: string) => void held.set(key, value),
    removeItem: (key: string) => void held.delete(key),
  } as unknown as Storage;
}

const json = (status: number, body: unknown, headers: Record<string, string> = {}) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json', ...headers } });

const refused = (retryAfter?: number) =>
  json(
    429,
    { status: 429, error: 'TooManyRequests', message: 'Too many attempts. Wait a moment and try again.' },
    retryAfter === undefined ? {} : { 'Retry-After': String(retryAfter) },
  );

/**
 * The server: every request with the old token is a 401, every request with
 * the new one succeeds, and renewing answers whatever the test says.
 */
function server(renew: () => Response | Promise<Response>) {
  const asked: string[] = [];

  const fetch = vi.fn(async (path: string, init?: RequestInit) => {
    asked.push(path);

    if (path === '/shifter/v1/auth/refresh') return renew();

    const bearer = (init?.headers as Record<string, string> | undefined)?.Authorization;

    return bearer === 'Bearer new-access'
      ? json(200, { ok: true })
      : json(401, { status: 401, error: 'Unauthorized', message: 'Token expired.' });
  });

  vi.stubGlobal('fetch', fetch);

  return { asked, renewals: () => asked.filter((path) => path === '/shifter/v1/auth/refresh').length };
}

/** The client, loaded afresh so that nothing one test left in it reaches the next. */
async function client() {
  vi.resetModules();

  return import('@/lib/api/http');
}

let assign: ReturnType<typeof vi.fn>;

beforeEach(() => {
  const local = storage();

  local.setItem('shifter.session', JSON.stringify(SESSION));
  assign = vi.fn();

  vi.stubGlobal('localStorage', local);
  vi.stubGlobal('location', { pathname: '/dashboard', origin: 'https://example.test', assign });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe('a session that needs renewing', () => {
  it('is renewed, and the request goes again with the new token', async () => {
    const { asked } = server(() => json(200, RENEWED));
    const { api, readSession } = await client();

    await expect(api('/shifter/v1/shifts')).resolves.toEqual({ ok: true });

    expect(asked).toEqual(['/shifter/v1/shifts', '/shifter/v1/auth/refresh', '/shifter/v1/shifts']);
    expect(readSession()).toEqual(RENEWED);
    expect(assign).not.toHaveBeenCalled();
  });

  it('ends when the server refuses the refresh token', async () => {
    server(() => json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is not valid.' }));
    const { api, readSession } = await client();

    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 401 });

    expect(readSession()).toBeNull();
    expect(assign).toHaveBeenCalledWith('/login?returnUrl=%2Fdashboard');
  });

  it('stays when the renewal is told to wait, and the caller hears the wait', async () => {
    server(() => refused(7));
    const { api, readSession, HttpError } = await client();

    const failure = await api('/shifter/v1/shifts').catch((error: unknown) => error);

    expect(failure).toBeInstanceOf(HttpError);
    expect(failure).toMatchObject({ status: 429, retryAfter: 7 });

    // Still signed in, still on the page.
    expect(readSession()).toEqual(SESSION);
    expect(assign).not.toHaveBeenCalled();
  });

  it.each([503, 408])('stays when the renewal is answered %i before it reached the server', async (status) => {
    server(() => json(status, { status, error: 'Error', message: 'Not now.' }));
    const { api, readSession } = await client();

    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status });

    expect(readSession()).toEqual(SESSION);
    expect(assign).not.toHaveBeenCalled();
  });

  // The refresh token may have been spent before the answer went wrong, and
  // nothing here can tell. Kept, it would be offered a second time.
  it.each([500, 502, 504])('ends when the server answers %i to the renewal', async (status) => {
    const { renewals } = server(() => json(status, { status, error: 'Error', message: 'Broken.' }));
    const { api, readSession } = await client();

    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 401 });

    expect(readSession()).toBeNull();
    expect(assign).toHaveBeenCalledWith('/login?returnUrl=%2Fdashboard');
    expect(renewals()).toBe(1);
  });

  it('ends when the renewal is not answered at all, and the token is not offered again', async () => {
    const { renewals } = server(() => {
      throw new TypeError('Failed to fetch');
    });
    const { api, readSession } = await client();

    await expect(api('/shifter/v1/days/2026-12-03', { method: 'PUT', body: {} })).rejects.toMatchObject({
      status: 401,
    });

    expect(readSession()).toBeNull();
    expect(assign).toHaveBeenCalledWith('/login?returnUrl=%2Fdashboard');

    // Whatever asks next has no session to renew.
    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 401 });
    expect(renewals()).toBe(1);
  });

  it('ends when the renewal is answered yes with something that cannot be read', async () => {
    server(() => new Response('{"access_token":"new-acc', { status: 200 }));
    const { api, readSession } = await client();

    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 401 });

    expect(readSession()).toBeNull();
    expect(assign).toHaveBeenCalledWith('/login?returnUrl=%2Fdashboard');
  });

  it('is asked for once by everything that needed it at the same moment', async () => {
    const { renewals } = server(() => json(200, RENEWED));
    const { api } = await client();

    await Promise.all([api('/shifter/v1/shifts'), api('/shifter/v1/sales'), api('/shifter/v1/locations')]);

    expect(renewals()).toBe(1);
  });

  it('is not asked for again until the wait the server named is over', async () => {
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    let answer: () => Response = () => refused(10);

    const { renewals } = server(() => answer());
    const { api, readSession } = await client();

    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 429 });
    await vi.advanceTimersByTimeAsync(1);

    // A page that keeps asking does not turn each of its requests into
    // another renewal the server has already said no to.
    await expect(api('/shifter/v1/sales')).rejects.toMatchObject({ status: 429 });
    await expect(api('/shifter/v1/locations')).rejects.toMatchObject({ status: 429 });

    expect(renewals()).toBe(1);

    // The wait over, it asks again and carries on as if nothing had happened.
    answer = () => json(200, RENEWED);
    await vi.advanceTimersByTimeAsync(10_000);

    await expect(api('/shifter/v1/shifts')).resolves.toEqual({ ok: true });

    expect(renewals()).toBe(2);
    expect(readSession()).toEqual(RENEWED);
  });

  it('does not wait longer than five minutes on the say-so of a header', async () => {
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    let answer: () => Response = () => refused(86_400);

    const { renewals } = server(() => answer());
    const { api } = await client();

    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 429 });

    answer = () => json(200, RENEWED);
    await vi.advanceTimersByTimeAsync(300_001);

    await expect(api('/shifter/v1/shifts')).resolves.toEqual({ ok: true });
    expect(renewals()).toBe(2);
  });

  it('is renewed for a download as well, and a download told to wait does not sign anybody out', async () => {
    server(() => refused(5));
    const { apiBlob, readSession } = await client();

    await expect(apiBlob('/shifter/v1/papers/income.pdf')).rejects.toMatchObject({ status: 429 });

    expect(readSession()).toEqual(SESSION);
    expect(assign).not.toHaveBeenCalled();
  });
});

describe('what somebody refused by a limit is told', () => {
  it('names the minutes when the wait is long', async () => {
    const { apiErrorMessage, HttpError } = await client();

    expect(apiErrorMessage(new HttpError(429, 'Too many attempts. Wait a moment and try again.', null, 3_420))).toBe(
      'Too many requests. Try again in 57 min.',
    );
    expect(apiErrorMessage(new HttpError(429, 'Too many attempts. Wait a moment and try again.', null, 60))).toBe(
      'Too many requests. Try again in 1 min.',
    );
  });

  it('says a moment when it is one, or when no wait was named', async () => {
    const { apiErrorMessage, HttpError } = await client();
    const moment = 'Too many attempts. Wait a moment and try again.';

    expect(apiErrorMessage(new HttpError(429, moment, null, 10))).toBe(moment);
    expect(apiErrorMessage(new HttpError(429, moment, null, null))).toBe(moment);
  });

  it('leaves the lock on a login to its own wording', async () => {
    const { apiErrorMessage, HttpError } = await client();

    expect(apiErrorMessage(new HttpError(429, 'Locked.', 'auth.locked', 900))).toBe(
      'Too many attempts. The door is closed; try again in 15 min.',
    );
  });
});
