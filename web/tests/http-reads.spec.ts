import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * The layer every read goes through: one request for the same read asked for
 * by several parts of a page at once, the lists kept for a minute, every write
 * forgetting what was read, a read the request limit turned away asked again
 * once, and a read nobody waits for any more cancelled.
 */

const SESSION = { access_token: 'access', refresh_token: 'refresh', expires_at: '2026-12-03T10:00:00Z' };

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

const refused = (retryAfter: string | null) =>
  json(
    429,
    { status: 429, error: 'TooManyRequests', message: 'Too many attempts. Wait a moment and try again.' },
    retryAfter === null ? {} : { 'Retry-After': retryAfter },
  );

interface Call {
  path: string;
  method: string;
  signal: AbortSignal | undefined;
}

/** The server: answers in the order the test lines answers up, and holds a request open where the test asks it to. */
function server() {
  const calls: Call[] = [];
  const replies: (() => Response | Promise<Response>)[] = [];

  vi.stubGlobal(
    'fetch',
    vi.fn(async (path: string, init?: RequestInit) => {
      calls.push({ path, method: init?.method ?? 'GET', signal: init?.signal ?? undefined });

      const reply = replies.shift();

      return reply === undefined ? json(200, { path }) : reply();
    }),
  );

  return { calls, replies };
}

/** A reply held until the test lets it go, or until the request is cancelled. */
function held(body: unknown) {
  let release!: () => void;
  const gate = new Promise<void>((resolve) => (release = resolve));

  return {
    release,
    reply: (signal?: AbortSignal) =>
      new Promise<Response>((resolve, reject) => {
        signal?.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')));
        void gate.then(() => resolve(json(200, body)));
      }),
  };
}

async function client() {
  vi.resetModules();

  return import('@/lib/api/http');
}

beforeEach(() => {
  const local = storage();

  local.setItem('shifter.session', JSON.stringify(SESSION));
  vi.stubGlobal('localStorage', local);
  vi.stubGlobal('location', { pathname: '/dashboard', origin: 'https://example.test', assign: vi.fn() });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe('the same read asked for at once', () => {
  it('goes to the server once, and each reader gets an object of its own', async () => {
    const { calls } = server();
    const { api } = await client();

    const [one, two, three] = await Promise.all([
      api<{ path: string }>('/shifter/v1/locations?archived=true'),
      api<{ path: string }>('/shifter/v1/locations?archived=true'),
      api<{ path: string }>('/shifter/v1/locations?archived=true'),
    ]);

    expect(calls).toHaveLength(1);
    expect(one).toEqual({ path: '/shifter/v1/locations?archived=true' });
    expect(two).toEqual(one);
    // Not one object handed round: a reader that sorts or edits what it got
    // cannot change what another reader holds.
    expect(two).not.toBe(one);
    expect(three).not.toBe(two);
  });

  it('is asked again once it has been answered, unless the reader asked to keep it', async () => {
    const { calls } = server();
    const { api } = await client();

    await api('/shifter/v1/days?from=2026-12-01&to=2026-12-31');
    await api('/shifter/v1/days?from=2026-12-01&to=2026-12-31');

    expect(calls).toHaveLength(2);
  });

  it('never shares a read made past every copy', async () => {
    const { calls } = server();
    const { api } = await client();

    await Promise.all([
      api('/shifter/v1/days?from=2026-12-05&to=2026-12-06', { fresh: true }),
      api('/shifter/v1/days?from=2026-12-05&to=2026-12-06', { fresh: true }),
    ]);

    expect(calls).toHaveLength(2);
  });
});

describe('a kept read', () => {
  it('is answered from what was read within the time asked for, and asked again after it', async () => {
    vi.useFakeTimers({ now: new Date('2026-12-03T10:00:00Z') });

    const { calls } = server();
    const { api } = await client();

    await api('/shifter/v1/shifts?archived=true', { keep: 60_000 });
    await vi.advanceTimersByTimeAsync(59_000);
    await api('/shifter/v1/shifts?archived=true', { keep: 60_000 });

    expect(calls).toHaveLength(1);

    await vi.advanceTimersByTimeAsync(2_000);
    await api('/shifter/v1/shifts?archived=true', { keep: 60_000 });

    expect(calls).toHaveLength(2);
  });

  it('is forgotten by any write, so a change made here is never hidden', async () => {
    const { calls } = server();
    const { api } = await client();

    await api('/shifter/v1/locations?archived=true', { keep: 60_000 });
    await api('/shifter/v1/locations', { body: { name: 'Бар' } });
    await api('/shifter/v1/locations?archived=true', { keep: 60_000 });

    expect(calls.map((call) => call.method)).toEqual(['GET', 'POST', 'GET']);
  });

  it('is not kept when a write went out while it was being read', async () => {
    const { calls, replies } = server();
    const slow = held([{ id: 1 }]);

    replies.push(() => slow.reply());

    const { api } = await client();
    const read = api('/shifter/v1/locations?archived=true', { keep: 60_000 });

    await Promise.resolve();
    await api('/shifter/v1/locations', { body: { name: 'Бар' } });
    slow.release();
    await read;

    await api('/shifter/v1/locations?archived=true', { keep: 60_000 });

    expect(calls.filter((call) => call.method === 'GET')).toHaveLength(2);
  });

  it('is forgotten when somebody else signs in', async () => {
    const { calls } = server();
    const { api, saveSession } = await client();

    await api('/shifter/v1/account', { keep: 60_000 });

    // A token whose subject is another account.
    const other = `x.${btoa(JSON.stringify({ sub: '99' }))}.y`;

    saveSession({ access_token: other, refresh_token: 'r', expires_at: '2026-12-03T10:00:00Z' });
    await api('/shifter/v1/account', { keep: 60_000 });

    expect(calls).toHaveLength(2);
  });
});

describe('a read nobody waits for any more', () => {
  it('is cancelled on the wire when its only reader cancels, and the reader hears an abort', async () => {
    const { calls, replies } = server();
    const slow = held({});

    replies.push(() => slow.reply(calls[0].signal));

    const { api, isAbort } = await client();
    const stop = new AbortController();
    const read = api('/shifter/v1/days?from=2000-01-01&to=2099-12-31', { signal: stop.signal }).catch((error) => error);

    await Promise.resolve();
    stop.abort();

    expect(isAbort(await read)).toBe(true);
    expect(calls[0].signal?.aborted).toBe(true);
  });

  it('stays on the wire while another reader still waits for it', async () => {
    const { calls, replies } = server();
    const slow = held({ ok: true });

    replies.push(() => slow.reply(calls[0].signal));

    const { api, isAbort } = await client();
    const stop = new AbortController();
    const leaving = api('/shifter/v1/days?from=2026-12-01&to=2026-12-31', { signal: stop.signal }).catch((error) => error);
    const staying = api('/shifter/v1/days?from=2026-12-01&to=2026-12-31');

    await Promise.resolve();
    stop.abort();
    slow.release();

    expect(isAbort(await leaving)).toBe(true);
    await expect(staying).resolves.toEqual({ ok: true });
    expect(calls).toHaveLength(1);
    expect(calls[0].signal?.aborted).toBe(false);
  });
});

describe('a refusal by the request limit', () => {
  it('sends a read again exactly once, after the wait the server named', async () => {
    vi.useFakeTimers();

    const { calls, replies } = server();

    replies.push(() => refused('3'));

    const { api } = await client();
    const read = api('/shifter/v1/days?from=2026-08-01&to=2026-08-31');

    await vi.advanceTimersByTimeAsync(2_900);
    expect(calls).toHaveLength(1);

    await vi.advanceTimersByTimeAsync(200);
    await expect(read).resolves.toEqual({ path: '/shifter/v1/days?from=2026-08-01&to=2026-08-31' });
    expect(calls).toHaveLength(2);
  });

  it('does not send a read a third time', async () => {
    vi.useFakeTimers();

    const { calls, replies } = server();

    replies.push(() => refused('1'), () => refused('1'));

    const { api } = await client();
    const read = api('/shifter/v1/days').catch((error: unknown) => error);

    await vi.advanceTimersByTimeAsync(1_500);

    expect(await read).toMatchObject({ status: 429 });
    expect(calls).toHaveLength(2);
  });

  it('renews the session when the read asked again meets an expired token', async () => {
    vi.useFakeTimers();

    const { calls, replies } = server();
    const renewed = { access_token: 'renewed', refresh_token: 'refresh-2', expires_at: '2026-12-03T10:15:00Z' };

    replies.push(
      () => refused('1'),
      () => json(401, { status: 401, error: 'Unauthorized', message: 'Token expired.' }),
      () => json(200, renewed),
    );

    const { api } = await client();
    const read = api('/shifter/v1/days?from=2026-08-01&to=2026-08-31');

    await vi.advanceTimersByTimeAsync(1_100);

    await expect(read).resolves.toEqual({ path: '/shifter/v1/days?from=2026-08-01&to=2026-08-31' });
    expect(calls.map((call) => call.path)).toEqual([
      '/shifter/v1/days?from=2026-08-01&to=2026-08-31',
      '/shifter/v1/days?from=2026-08-01&to=2026-08-31',
      '/shifter/v1/auth/refresh',
      '/shifter/v1/days?from=2026-08-01&to=2026-08-31',
    ]);
  });

  it('does not hold a read for a wait longer than ten seconds', async () => {
    const { calls, replies } = server();

    replies.push(() => refused('3600'));

    const { api } = await client();

    await expect(api('/shifter/v1/assistant/report')).rejects.toMatchObject({ status: 429, retryAfter: 3600 });
    expect(calls).toHaveLength(1);
  });

  it.each(['POST', 'PUT', 'DELETE'])('never sends a %s again', async (method) => {
    const { calls, replies } = server();

    replies.push(() => refused('1'));

    const { api } = await client();

    await expect(api('/shifter/v1/days/2026-12-01', { method, body: {} })).rejects.toMatchObject({ status: 429 });
    expect(calls).toHaveLength(1);
  });
});

describe('what a failure is called', () => {
  it.each([500, 502, 503])('a %i is the same plain sentence, whatever the server wrote', async (status) => {
    const { apiErrorMessage, HttpError, SERVER_TROUBLE } = await client();

    expect(apiErrorMessage(new HttpError(status, 'Internal server error.'))).toBe(SERVER_TROUBLE);
  });

  it('a request that never landed says so, without the address or a question for a developer', async () => {
    const { apiErrorMessage, NO_CONNECTION } = await client();
    const message = apiErrorMessage(new TypeError('Failed to fetch'));

    expect(message).toBe(NO_CONNECTION);
    expect(message).not.toContain('example.test');
    expect(message).not.toMatch(/running/i);
  });
});
