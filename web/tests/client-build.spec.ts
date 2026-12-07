import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { buildName, clientTag } from '@/lib/build';

/*
 * Which build the site is, said to the server. A crash report used to say
 * «dev» from every bundle production ever served, and no request said
 * anything, so the request log could not tell the site from a phone build
 * old enough to be turned off: both logged as «none».
 */

const SHA = '3F2A1BC9d0e4f5a6b7c8d9e0f1a2b3c4d5e6f7a8';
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

interface Sent {
  path: string;
  method: string;
  headers: Record<string, string>;
  body: unknown;
}

/** The server: answers 200 to everything unless the test lines up another answer, and keeps what each request said. */
function server(replies: (() => Response)[] = []) {
  const sent: Sent[] = [];

  vi.stubGlobal(
    'fetch',
    vi.fn(async (path: string, init?: RequestInit) => {
      sent.push({
        path,
        method: init?.method ?? 'GET',
        headers: { ...(init?.headers as Record<string, string> | undefined) },
        body: typeof init?.body === 'string' ? JSON.parse(init.body) : init?.body,
      });

      return replies.shift()?.() ?? new Response(JSON.stringify({ ok: true }), { status: 200 });
    }),
  );

  return sent;
}

/** The modules as a bundle built from `build` has them. */
async function built(build: string | undefined) {
  vi.resetModules();

  if (build === undefined) vi.stubEnv('NEXT_PUBLIC_BUILD', '');
  else vi.stubEnv('NEXT_PUBLIC_BUILD', build);

  return {
    http: await import('@/lib/api/http'),
    report: await import('@/lib/diagnostics/report'),
  };
}

beforeEach(() => {
  const local = storage();

  local.setItem('shifter.session', JSON.stringify(SESSION));
  vi.stubGlobal('localStorage', local);
  vi.stubGlobal('sessionStorage', storage());
  vi.stubGlobal('location', { pathname: '/dashboard', origin: 'https://example.test', assign: vi.fn() });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
});

describe('the build', () => {
  it('is the commit it was built from, in git’s short form', () => {
    expect(buildName(SHA)).toBe('3f2a1bc');
  });

  it('is «dev» for a bundle built without one', () => {
    expect(buildName(undefined)).toBe('dev');
    expect(buildName('  ')).toBe('dev');
  });

  it('keeps nothing a log line could be broken with', () => {
    expect(buildName('v1.2 <script>\n')).toBe('v1.2script');
  });

  it('names the site the way the phone names itself', () => {
    expect(clientTag('3f2a1bc')).toBe('web/3f2a1bc');
  });
});

describe('every request to the server', () => {
  it('says which build of the site sent it, reads, writes, files and reads past every copy alike', async () => {
    const sent = server();
    const { http } = await built(SHA);

    await http.api('/shifter/v1/locations');
    await http.api('/shifter/v1/days?from=2026-12-01&to=2026-12-01', { fresh: true });
    await http.api('/shifter/v1/days/2026-12-01', { method: 'PUT', body: { tips: 1 } });
    await http.api('/shifter/v1/papers', { body: new FormData() });
    await http.api('/shifter/v1/live/finish', { body: {}, keepalive: true });
    await http.apiBlob('/shifter/v1/report.pdf');

    expect(sent).toHaveLength(6);

    for (const request of sent) expect(request.headers['X-Shifter-Client'], request.path).toBe('web/3f2a1bc');
  });

  it('says so when it renews the session too', async () => {
    const sent = server([
      () => new Response(JSON.stringify({ status: 401, message: 'Expired.' }), { status: 401 }),
      () => new Response(JSON.stringify({ ...SESSION, access_token: 'renewed' }), { status: 200 }),
    ]);
    const { http } = await built(SHA);

    await http.api('/shifter/v1/locations');

    expect(sent.map((request) => request.path)).toEqual(['/shifter/v1/locations', '/shifter/v1/auth/refresh', '/shifter/v1/locations']);

    for (const request of sent) expect(request.headers['X-Shifter-Client'], request.path).toBe('web/3f2a1bc');
  });

  it('says «web/dev» from a bundle built without a commit', async () => {
    const sent = server();
    const { http } = await built(undefined);

    await http.api('/shifter/v1/locations');

    expect(sent[0].headers['X-Shifter-Client']).toBe('web/dev');
  });
});

describe('a crash report', () => {
  it('names the build it came from', async () => {
    const sent = server();
    const { report } = await built(SHA);

    vi.stubGlobal('window', { location: { pathname: '/dashboard' } });
    report.reportCaughtError(new Error('broke'));

    expect(sent).toHaveLength(1);
    expect(sent[0].path).toBe('/shifter/v1/status/client-error');
    expect(sent[0].body).toMatchObject({ build: '3f2a1bc', message: 'caught: Error: broke' });
    expect(sent[0].headers['X-Shifter-Client']).toBe('web/3f2a1bc');
  });
});
