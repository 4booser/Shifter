import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { AUTH_PATHS } from '@/lib/auth/session';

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
    key: (index: number) => [...held.keys()][index] ?? null,
    get length() {
      return held.size;
    },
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

/** Web Locks as a browser gives them: one holder per name, the rest in line. Shared by every tab of the site. */
function locks() {
  const queues = new Map<string, Promise<unknown>>();

  return {
    request: (name: string, callback: () => Promise<unknown>) => {
      const before = queues.get(name) ?? Promise.resolve();
      const turn = before.then(callback, callback);

      queues.set(name, turn.catch(() => undefined));

      return turn;
    },
  };
}

describe('a session shared by several tabs', () => {
  /** Two tabs of one browser: the same storage and locks, each with its own copy of the client. */
  async function tabs() {
    vi.resetModules();
    const first = await import('@/lib/api/http');

    vi.resetModules();
    const second = await import('@/lib/api/http');

    return [first, second] as const;
  }

  /** A server whose refresh answers only when the test says, so both tabs are caught waiting on it. */
  function slowServer() {
    let release: () => void = () => undefined;
    const answered = new Promise<void>((resolve) => (release = resolve));
    const handle = server(async () => {
      await answered;

      return json(200, RENEWED);
    });

    return { ...handle, release };
  }

  it('asks the server once when two tabs are refused at the same moment', async () => {
    vi.stubGlobal('navigator', { locks: locks(), onLine: true });

    const { renewals, release } = slowServer();
    const [one, two] = await tabs();

    const both = Promise.all([one.api('/shifter/v1/shifts'), two.api('/shifter/v1/sales')]);

    await vi.waitFor(() => expect(renewals()).toBe(1));
    release();

    await expect(both).resolves.toEqual([{ ok: true }, { ok: true }]);

    expect(renewals()).toBe(1);
    expect(one.readSession()).toEqual(RENEWED);
    expect(assign).not.toHaveBeenCalled();
  });

  it('goes again with what another tab stored, without renewing, when its own token is already old', async () => {
    vi.stubGlobal('navigator', { locks: locks(), onLine: true });

    let renewedMeanwhile = false;
    const { renewals } = server(() => json(200, RENEWED));
    const fetch = globalThis.fetch as unknown as ReturnType<typeof vi.fn<(path: string, init?: RequestInit) => Promise<Response>>>;
    const answer = fetch.getMockImplementation()!;

    // The request leaves with the old token, and by the time its 401 is back
    // another tab has renewed the session in storage.
    fetch.mockImplementation(async (path: string, init?: RequestInit) => {
      const response = await answer(path, init);

      if (!renewedMeanwhile && path === '/shifter/v1/shifts') {
        renewedMeanwhile = true;
        localStorage.setItem('shifter.session', JSON.stringify(RENEWED));
      }

      return response;
    });

    const { api, readSession } = await client();

    await expect(api('/shifter/v1/shifts')).resolves.toEqual({ ok: true });

    expect(renewals()).toBe(0);
    expect(readSession()).toEqual(RENEWED);
  });

  it('still renews, one tab at a time, in a browser without Web Locks', async () => {
    vi.stubGlobal('navigator', { onLine: true });

    const { renewals } = server(() => json(200, RENEWED));
    const { api } = await client();

    await expect(api('/shifter/v1/shifts')).resolves.toEqual({ ok: true });

    expect(renewals()).toBe(1);
  });

  it('keeps the session in a tab refused for a token another tab spent a moment before', async () => {
    vi.stubGlobal('navigator', { onLine: true });

    let release: () => void = () => undefined;
    const answered = new Promise<void>((resolve) => (release = resolve));
    let offers = 0;

    const { renewals } = server(async () => {
      offers += 1;

      if (offers === 1) {
        await answered;

        return json(200, RENEWED);
      }

      // Without Web Locks the second tab offers the same token. The server
      // has spent it by the time it reads it, and the first tab has the pair.
      release();
      await vi.waitFor(() => expect(localStorage.getItem('shifter.session')).toContain('new-refresh'));

      return json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is invalid or expired.' });
    });

    const [one, two] = await tabs();

    await expect(Promise.all([one.api('/shifter/v1/shifts'), two.api('/shifter/v1/sales')])).resolves.toEqual([
      { ok: true },
      { ok: true },
    ]);

    expect(renewals()).toBe(2);
    expect(two.readSession()).toEqual(RENEWED);
    expect(assign).not.toHaveBeenCalled();
  });

  /** What the tabs have said in storage about renewals of their own under way. */
  const marks = (): Record<string, string> => {
    const found: Record<string, string> = {};

    for (let index = 0; index < localStorage.length; index += 1) {
      const key = localStorage.key(index)!;

      if (key.startsWith('shifter.renewing.')) found[key] = localStorage.getItem(key)!;
    }

    return found;
  };

  /** The window storage events arrive at: another tab writing the session is heard here. */
  const windowOfTab = () => {
    const target = new EventTarget();

    vi.stubGlobal('window', target);

    return {
      /** What a browser does in every other tab when one of them writes the session. */
      storageChanged: () => target.dispatchEvent(Object.assign(new Event('storage'), { key: 'shifter.session' })),
    };
  };

  it('keeps the session in a tab refused before the tab that spent the token has stored the new pair', async () => {
    vi.stubGlobal('navigator', { onLine: true });

    const { storageChanged } = windowOfTab();
    let release: () => void = () => undefined;
    const answered = new Promise<void>((resolve) => (release = resolve));
    let offers = 0;

    const { renewals } = server(async () => {
      offers += 1;

      // The first tab's renewal is still on its way back.
      if (offers === 1) {
        await answered;

        return json(200, RENEWED);
      }

      // The second tab offers the same token, and its refusal comes back first.
      return json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is invalid or expired.' });
    });

    const [one, two] = await tabs();
    const both = Promise.all([one.api('/shifter/v1/shifts'), two.api('/shifter/v1/sales')]);

    await vi.waitFor(() => expect(renewals()).toBe(2));
    // Refused, and nothing new in storage yet.
    await new Promise((resolve) => setTimeout(resolve, 50));

    expect(localStorage.getItem('shifter.session')).toContain('old-refresh');
    expect(assign).not.toHaveBeenCalled();

    release();
    await vi.waitFor(() => expect(localStorage.getItem('shifter.session')).toContain('new-refresh'));
    storageChanged();

    await expect(both).resolves.toEqual([{ ok: true }, { ok: true }]);

    expect(two.readSession()).toEqual(RENEWED);
    expect(assign).not.toHaveBeenCalled();
  });

  it('ends the session in a tab refused without Web Locks once nothing has changed in storage for two seconds', async () => {
    vi.stubGlobal('navigator', { onLine: true });
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    windowOfTab();
    server(() => json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is not valid.' }));

    const { api, readSession } = await client();
    const failure = api('/shifter/v1/shifts').catch((error: unknown) => error);

    await vi.advanceTimersByTimeAsync(1_900);

    expect(readSession()).toEqual(SESSION);
    expect(assign).not.toHaveBeenCalled();

    await vi.advanceTimersByTimeAsync(200);

    await expect(failure).resolves.toMatchObject({ status: 401 });
    expect(readSession()).toBeNull();
    expect(assign).toHaveBeenCalledWith('/login?returnUrl=%2Fdashboard');
  });

  it('keeps the session in a tab refused without Web Locks while another tab’s renewal takes five seconds to come back', async () => {
    vi.stubGlobal('navigator', { onLine: true });
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    const { storageChanged } = windowOfTab();
    let offers = 0;

    const { renewals } = server(async () => {
      offers += 1;

      // The first offer spends the token, and its answer is slow to come back.
      if (offers === 1) {
        await new Promise((resolve) => setTimeout(resolve, 5_000));

        return json(200, RENEWED);
      }

      return json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is invalid or expired.' });
    });

    const [one, two] = await tabs();
    const both = Promise.all([one.api('/shifter/v1/shifts'), two.api('/shifter/v1/sales')]);

    await vi.advanceTimersByTimeAsync(100);
    expect(renewals()).toBe(2);

    // Refused long since, and still waiting on the other tab.
    await vi.advanceTimersByTimeAsync(4_800);

    expect(localStorage.getItem('shifter.session')).toContain('old-refresh');
    expect(assign).not.toHaveBeenCalled();

    await vi.advanceTimersByTimeAsync(200);
    expect(localStorage.getItem('shifter.session')).toContain('new-refresh');
    storageChanged();

    await expect(both).resolves.toEqual([{ ok: true }, { ok: true }]);

    expect(two.readSession()).toEqual(RENEWED);
    expect(assign).not.toHaveBeenCalled();
    // Nothing is left to say that anybody is renewing.
    expect(Object.keys(marks())).toEqual([]);
  });

  it('ends the session no later than a renewal is given, where the tab renewing was closed halfway', async () => {
    vi.stubGlobal('navigator', { onLine: true });
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    windowOfTab();
    // What a tab closed in the middle of its renewal leaves behind: its mark,
    // and never a new pair.
    localStorage.setItem('shifter.renewing.closed', String(Date.now()));
    server(() => json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is invalid or expired.' }));

    const { api, readSession } = await client();
    const failure = api('/shifter/v1/shifts').catch((error: unknown) => error);

    await vi.advanceTimersByTimeAsync(14_900);

    expect(readSession()).toEqual(SESSION);
    expect(assign).not.toHaveBeenCalled();

    await vi.advanceTimersByTimeAsync(200);

    await expect(failure).resolves.toMatchObject({ status: 401 });
    expect(readSession()).toBeNull();
    expect(assign).toHaveBeenCalledWith('/login?returnUrl=%2Fdashboard');
  });

  it('ends the session once the tab it was waiting on says its own renewal failed', async () => {
    vi.stubGlobal('navigator', { onLine: true });
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    const target = new EventTarget();

    vi.stubGlobal('window', target);
    localStorage.setItem('shifter.renewing.other', String(Date.now()));
    server(() => json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is invalid or expired.' }));

    const { api, readSession } = await client();
    const failure = api('/shifter/v1/shifts').catch((error: unknown) => error);

    await vi.advanceTimersByTimeAsync(3_000);
    expect(readSession()).toEqual(SESSION);

    // The other tab was refused as well, and takes its mark out.
    localStorage.removeItem('shifter.renewing.other');
    target.dispatchEvent(Object.assign(new Event('storage'), { key: 'shifter.renewing.other' }));
    await vi.advanceTimersByTimeAsync(10);

    await expect(failure).resolves.toMatchObject({ status: 401 });
    expect(readSession()).toBeNull();
  });

  it('marks a renewal made without Web Locks while it is out, and only then', async () => {
    vi.stubGlobal('navigator', { onLine: true });

    let release: () => void = () => undefined;
    const answered = new Promise<void>((resolve) => (release = resolve));
    let seen: Record<string, string> = {};

    server(async () => {
      seen = marks();
      await answered;

      return json(200, RENEWED);
    });

    const { api } = await client();
    const done = api('/shifter/v1/shifts');

    await vi.waitFor(() => expect(Object.keys(seen)).toHaveLength(1));
    release();
    await done;

    expect(Object.values(seen)[0]).toMatch(/^\d+$/);
    expect(marks()).toEqual({});
  });

  it('ends the session at once in a tab that renewed under the lock, with nobody to wait for', async () => {
    vi.stubGlobal('navigator', { locks: locks(), onLine: true });
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    windowOfTab();
    server(() => json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is not valid.' }));

    const { api, readSession } = await client();
    const failure = api('/shifter/v1/shifts').catch((error: unknown) => error);

    await vi.advanceTimersByTimeAsync(10);

    await expect(failure).resolves.toMatchObject({ status: 401 });
    expect(readSession()).toBeNull();
    expect(assign).toHaveBeenCalledWith('/login?returnUrl=%2Fdashboard');
  });

  it('asks the address the server answers at', async () => {
    const { asked } = server(() => json(200, RENEWED));
    const { api } = await client();

    await api('/shifter/v1/shifts');

    expect(asked).toContain(AUTH_PATHS.refresh);
    expect(AUTH_PATHS.refresh).toBe('/shifter/v1/auth/refresh');
  });
});

describe('a renewal told to wait', () => {
  it('waits as long as it was told, then offers the same token and sends the request once more', async () => {
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    const offered: { at: number; token: string }[] = [];
    let answer: () => Response = () => refused(2);

    vi.stubGlobal(
      'fetch',
      vi.fn(async (path: string, init?: RequestInit) => {
        if (path === AUTH_PATHS.refresh) {
          offered.push({ at: Date.now(), token: (JSON.parse(String(init?.body)) as { refresh_token: string }).refresh_token });

          return answer();
        }

        const bearer = (init?.headers as Record<string, string> | undefined)?.Authorization;

        return bearer === 'Bearer new-access'
          ? json(200, { ok: true })
          : json(401, { status: 401, error: 'Unauthorized', message: 'Token expired.' });
      }),
    );

    const { api } = await client();
    const start = Date.now();

    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 429, retryAfter: 2 });

    await vi.advanceTimersByTimeAsync(1_000);
    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 429 });
    expect(offered).toHaveLength(1);

    answer = () => json(200, RENEWED);
    await vi.advanceTimersByTimeAsync(1_000);

    const calls = (globalThis.fetch as ReturnType<typeof vi.fn>).mock.calls.length;

    await expect(api('/shifter/v1/shifts')).resolves.toEqual({ ok: true });

    expect(offered).toHaveLength(2);
    expect(offered[1].at - start).toBeGreaterThanOrEqual(2_000);
    expect(offered.map((entry) => entry.token)).toEqual(['old-refresh', 'old-refresh']);
    // The request, the renewal, the request once more.
    expect((globalThis.fetch as ReturnType<typeof vi.fn>).mock.calls.length - calls).toBe(3);
  });
});

describe('a session the server ended', () => {
  it('leaves nothing of the person in the browser but what its owner comes back for', async () => {
    server(() => json(401, { status: 401, error: 'Unauthorized', message: 'Refresh token is not valid.' }));

    for (const key of ['shifter.mono.token', 'shifter.mono.cache', 'shifter.bank.lock', 'shifter.achievements', 'shifter.break']) {
      localStorage.setItem(key, 'x');
    }

    localStorage.setItem('shifter.liveShift', '{"shiftId":1}');
    localStorage.setItem('shifter.settings', '{"language":"uk"}');

    const deleted: string[] = [];

    vi.stubGlobal('caches', {
      keys: async () => ['shifter-data-abc', 'shifter-shell-abc'],
      delete: async (name: string) => {
        deleted.push(name);

        return true;
      },
    });

    const { api } = await client();

    await expect(api('/shifter/v1/shifts')).rejects.toMatchObject({ status: 401 });

    for (const key of ['shifter.mono.token', 'shifter.mono.cache', 'shifter.bank.lock', 'shifter.achievements', 'shifter.break']) {
      expect(localStorage.getItem(key)).toBeNull();
    }

    // Its owner's running clock, and the browser's own settings, stay.
    expect(localStorage.getItem('shifter.liveShift')).not.toBeNull();
    expect(localStorage.getItem('shifter.settings')).not.toBeNull();
    expect(deleted).toEqual(['shifter-data-abc']);
    expect(assign).toHaveBeenCalledWith('/login?returnUrl=%2Fdashboard');
  });
});
