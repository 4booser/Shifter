import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * The worker's copy of the API's answers is a copy of somebody's records. It
 * keeps the newest few hundred answers and lets the oldest go, and an answer
 * older than a month is not given out offline as if it were the record.
 */

const ORIGIN = 'http://localhost';

/** sw.js with one cache, kept in insertion order the way the Cache API lists it, and a network that can go. */
function worker() {
  const listeners = new Map<string, (event: { request: Request; respondWith: (answer: Promise<Response>) => void }) => void>();
  const store = new Map<string, Response>();
  let online = true;

  const network = async (input: Request | string) => {
    if (!online) throw new TypeError('Failed to fetch');

    const url = new URL(typeof input === 'string' ? input : input.url, ORIGIN);

    return new Response(JSON.stringify({ path: url.pathname + url.search }), { status: 200 });
  };

  const key = (request: Request | string) => new URL(typeof request === 'string' ? request : request.url, ORIGIN).href;

  const cache = {
    put: async (request: Request | string, response: Response) => {
      // A put replaces the entry and moves it to the end, as Cache.put does.
      store.delete(key(request));
      store.set(key(request), response);
    },
    keys: async () => [...store.keys()].map((href) => new Request(href)),
    delete: async (request: Request | string) => store.delete(key(request)),
  };

  const caches = {
    open: async () => cache,
    keys: async () => [],
    match: async (request: Request | string) => store.get(key(request))?.clone(),
  };

  const scope = {
    location: { origin: ORIGIN },
    addEventListener: (type: string, listener: never) => listeners.set(type, listener),
  };

  new Function('self', 'caches', 'fetch', readFileSync(join(__dirname, '../public/sw.js'), 'utf8'))(scope, caches, network);

  const read = async (path: string): Promise<Response> => {
    let answer: Promise<Response> | undefined;

    listeners.get('fetch')?.({ request: new Request(new URL(path, ORIGIN)), respondWith: (promise) => (answer = promise) });

    const response = await answer!;

    // The copy is put away beside the answer; let it land.
    await vi.advanceTimersByTimeAsync(0);

    return response;
  };

  /** Whether the worker answers a read at all, rather than leaving it to the browser. */
  const answers = (path: string): boolean => {
    let answered = false;

    listeners.get('fetch')?.({ request: new Request(new URL(path, ORIGIN)), respondWith: () => (answered = true) });

    return answered;
  };

  return {
    read,
    answers,
    kept: () => [...store.keys()].map((href) => new URL(href).pathname + new URL(href).search),
    offline: () => (online = false),
  };
}

beforeEach(() => {
  vi.useFakeTimers({ now: new Date('2026-12-01T10:00:00Z') });
});

afterEach(() => {
  vi.useRealTimers();
});

describe('the copy of the answers the API gave', () => {
  it('keeps the newest four hundred and lets the oldest go', async () => {
    const sw = worker();

    for (let index = 0; index < 405; index += 1) await sw.read(`/shifter/v1/days?page=${index}`);

    // The five oldest went.
    expect(sw.kept()).toHaveLength(400);
    expect(sw.kept()).not.toContain('/shifter/v1/days?page=4');
    expect(sw.kept()).toContain('/shifter/v1/days?page=5');

    // Read again, page 10 is new again; six more readings let go of the six
    // oldest after it, page 11 among them, and not of page 10.
    await sw.read('/shifter/v1/days?page=10');

    for (let index = 405; index < 411; index += 1) await sw.read(`/shifter/v1/days?page=${index}`);

    const kept = sw.kept();

    expect(kept).toHaveLength(400);
    expect(kept).not.toContain('/shifter/v1/days?page=9');
    expect(kept).not.toContain('/shifter/v1/days?page=11');
    expect(kept).toContain('/shifter/v1/days?page=10');
    expect(kept).toContain('/shifter/v1/days?page=410');
  });

  it('leaves a listing’s photo to the browser’s own cache, so the board does not push the records out', async () => {
    const sw = worker();

    expect(sw.answers('/shifter/v1/gigs/photos/0123456789abcdef0123456789abcdef')).toBe(false);
    expect(sw.kept()).toEqual([]);

    // The listings themselves are still an answer like any other.
    expect(sw.answers('/shifter/v1/gigs?from=2026-12-01&to=2026-12-31&employment=freelance')).toBe(true);
  });

  it('answers offline with a copy from this month, and not with one older than that', async () => {
    const sw = worker();

    await sw.read('/shifter/v1/stats?year=2026');
    vi.setSystemTime(new Date('2026-12-20T10:00:00Z'));
    await sw.read('/shifter/v1/days?from=2026-12-01&to=2026-12-31');
    vi.setSystemTime(new Date('2027-01-05T10:00:00Z'));

    sw.offline();

    const recent = await sw.read('/shifter/v1/days?from=2026-12-01&to=2026-12-31');

    expect(await recent.json()).toEqual({ path: '/shifter/v1/days?from=2026-12-01&to=2026-12-31' });
    await expect(sw.read('/shifter/v1/stats?year=2026')).rejects.toThrow();
  });
});
