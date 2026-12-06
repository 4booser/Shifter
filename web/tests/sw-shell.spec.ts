import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { PRIMARY } from '@/components/layout/nav';

/**
 * The real sw.js, run against a server that answers the way ours does.
 *
 * The export writes one file per page, dashboard.html, and the server hands
 * it out for /dashboard only. Anything else it does not know, /dashboard/ with
 * a slash included, gets the landing page. The worker once kept every page by
 * its slashed address, so its cache was six copies of the landing, and a page
 * opened offline came up as the landing, a blank page or an error in English.
 */

const ORIGIN = 'http://localhost';
const WEB = join(__dirname, '..');
const LANDING = 'the landing page';

const own = JSON.parse(readFileSync(join(WEB, '../shared/navigation/own-path.cases.json'), 'utf8')) as {
  own: string[];
  not_own: string[];
};

/** Whether the export has a page for this address: app/<path>/page.tsx, which a static export without trailing slashes writes as <path>.html. */
const exported = (path: string) => existsSync(join(WEB, 'src/app', path.slice(1), 'page.tsx'));

/** A page of the export as it comes: its words, and a script of its own it names. */
const pageOf = (path: string) => `page ${path}<script src="/_next/static/chunks${path}.js" async=""></script>`;

/** What our server answers for a page: the page for its own address without a slash, the landing for anything else. */
const serve = (pathname: string) => (pathname.length > 1 && !pathname.endsWith('/') && exported(pathname) ? pageOf(pathname) : LANDING);

type Listener = (event: Record<string, unknown>) => void;

interface MatchOptions {
  ignoreSearch?: boolean;
  ignoreVary?: boolean;
}

/** sw.js as a browser would run it, its caches kept in maps and its network a function. */
function worker({ languages = ['ru-RU'], missing = [] }: { languages?: string[]; missing?: string[] } = {}) {
  const listeners = new Map<string, Listener>();
  const stores = new Map<string, Map<string, Response>>();
  const asked: string[] = [];
  let online = true;

  const network = async (input: Request | string) => {
    if (!online) throw new TypeError('Failed to fetch');

    const url = new URL(typeof input === 'string' ? input : input.url, ORIGIN);

    if (url.pathname.startsWith('/shifter/v1/')) return new Response('{"api":true}', { status: 200 });
    if (missing.includes(url.pathname)) return new Response('Not Found', { status: 404 });
    if (url.pathname.startsWith('/_next/static/')) return new Response(`script ${url.pathname}`, { status: 200 });

    return new Response(serve(url.pathname), { status: 200, headers: { 'Content-Type': 'text/html' } });
  };

  const href = (request: Request | string) => new URL(typeof request === 'string' ? request : request.url, ORIGIN).href;
  const bare = (address: string) => address.split('?')[0];

  const find = (store: Map<string, Response>, request: Request | string, options: MatchOptions = {}) => {
    const wanted = href(request);

    for (const [key, response] of store) {
      if (key === wanted || (options.ignoreSearch === true && bare(key) === bare(wanted))) return response.clone();
    }

    return undefined;
  };

  const open = async (name: string) => {
    const store = stores.get(name) ?? new Map<string, Response>();

    stores.set(name, store);

    return {
      // As Cache.add does: an answer that is not ok is refused, not kept.
      add: async (request: string) => {
        const response = await network(request);

        if (!response.ok) throw new TypeError(`Request failed: ${response.status}`);

        store.set(href(request), response);
      },
      put: async (request: Request | string, response: Response) => void store.set(href(request), response),
      match: async (request: Request | string, options?: MatchOptions) => find(store, request, options),
    };
  };

  const caches = {
    open,
    keys: async () => [...stores.keys()],
    delete: async (name: string) => stores.delete(name),
    match: async (request: Request | string, options?: MatchOptions) => {
      if (typeof request === 'string') asked.push(request);

      for (const store of stores.values()) {
        const found = find(store, request, options);

        if (found) return found;
      }

      return undefined;
    },
  };

  const opened: string[] = [];
  const scope = {
    location: { origin: ORIGIN },
    navigator: { languages },
    addEventListener: (type: string, listener: Listener) => listeners.set(type, listener),
    skipWaiting: async () => undefined,
    clients: { claim: async () => undefined, matchAll: async () => [], openWindow: async (url: string) => void opened.push(url) },
    registration: { showNotification: async () => undefined },
  };

  new Function('self', 'caches', 'fetch', readFileSync(join(WEB, 'public/sw.js'), 'utf8'))(scope, caches, network);

  const install = async () => {
    let done: Promise<unknown> = Promise.resolve();

    listeners.get('install')?.({ waitUntil: (promise: Promise<unknown>) => (done = promise) });
    await done;
  };

  /** A request as the page makes it. Undefined when the worker lets it through to the network untouched. */
  const fetchAs = (path: string, mode: RequestMode | 'navigate' = 'navigate'): Promise<Response> | undefined => {
    // undici refuses to build a navigate request, and the worker reads only the mode off it.
    const request = new Request(new URL(path, ORIGIN));
    const seen = new Proxy(request, {
      get: (target, key) => (key === 'mode' ? mode : Reflect.get(target, key, target)),
    });
    let answer: Promise<Response> | undefined;

    listeners.get('fetch')?.({ request: seen, respondWith: (promise: Promise<Response>) => (answer = promise) });

    return answer;
  };

  const click = async (url: unknown) => {
    let done: Promise<unknown> = Promise.resolve();

    listeners.get('notificationclick')?.({
      notification: { close: () => undefined, data: { url } },
      waitUntil: (promise: Promise<unknown>) => (done = promise),
    });
    await done;

    return opened.pop();
  };

  return {
    install,
    fetchAs,
    click,
    asked,
    stores,
    offline: () => void (online = false),
  };
}

/** Everything kept, as paths. */
const keptAll = (stores: Map<string, Map<string, Response>>) =>
  [...stores.values()].flatMap((store) => [...store.keys()]).map((key) => new URL(key).pathname + new URL(key).search);

/** The pages kept, as paths: everything but the build's own files. */
const keptPaths = (stores: Map<string, Map<string, Response>>) => keptAll(stores).filter((path) => !path.startsWith('/_next/'));

const text = async (answer: Promise<Response> | undefined) => {
  expect(answer).toBeDefined();

  return (await answer!).text();
};

describe('the pages kept at install', () => {
  it('are each kept by an address the server answers with that page', async () => {
    const sw = worker();

    await sw.install();

    const kept = keptPaths(sw.stores);

    expect(kept.length).toBeGreaterThan(0);

    for (const path of kept) {
      expect(path, `${path} ends in a slash, which the server answers with the landing`).not.toMatch(/\/$/);
      expect(exported(path), `${path} is no page of the export`).toBe(true);

      if (existsSync(join(WEB, 'out'))) expect(existsSync(join(WEB, 'out', `${path}.html`)), `out${path}.html`).toBe(true);
    }

    for (const store of sw.stores.values()) {
      for (const [key, response] of store) {
        const path = new URL(key).pathname;

        if (!path.startsWith('/_next/')) expect(await response.clone().text(), key).toBe(pageOf(path));
      }
    }
  });

  it('bring the scripts each of them names, so a page nobody has opened yet still runs offline', async () => {
    const sw = worker();

    await sw.install();

    const kept = keptAll(sw.stores);

    for (const path of keptPaths(sw.stores)) expect(kept).toContain(`/_next/static/chunks${path}.js`);

    sw.offline();

    expect(await text(sw.fetchAs('/_next/static/chunks/stats.js', 'no-cors'))).toBe('script /_next/static/chunks/stats.js');
  });

  it('leave out a page whose files could not all be had, so the calendar answers for it instead of a broken page', async () => {
    const sw = worker({ missing: ['/_next/static/chunks/stats.js'] });

    await sw.install();

    expect(keptPaths(sw.stores)).not.toContain('/stats');
    expect(keptPaths(sw.stores)).toContain('/payouts');

    sw.offline();

    expect(await text(sw.fetchAs('/stats'))).toBe(pageOf('/dashboard'));
  });

  it('take in every first-level tab, the manifest’s start and every shortcut it offers', async () => {
    const manifest = JSON.parse(readFileSync(join(WEB, 'public/manifest.webmanifest'), 'utf8')) as {
      start_url: string;
      shortcuts: { url: string }[];
    };
    const sw = worker();

    await sw.install();

    const kept = keptPaths(sw.stores);
    const wanted = [
      ...PRIMARY.map((item) => item.href),
      manifest.start_url,
      ...manifest.shortcuts.map((shortcut) => shortcut.url),
    ].map((url) => new URL(url, ORIGIN).pathname);

    for (const path of wanted) expect(kept).toContain(path);
  });

  it('rest on an export that writes dashboard.html rather than dashboard/index.html', () => {
    expect(readFileSync(join(WEB, 'next.config.ts'), 'utf8')).toMatch(/trailingSlash:\s*false/);
  });
});

describe('a page opened with the network gone', () => {
  const offlineAfterInstall = async (languages?: string[]) => {
    const sw = worker({ languages });

    await sw.install();
    sw.offline();

    return sw;
  };

  it('is its own page where one was kept', async () => {
    const sw = await offlineAfterInstall();

    expect(await text(sw.fetchAs('/payouts'))).toBe(pageOf('/payouts'));
    expect(await text(sw.fetchAs('/stats'))).toBe(pageOf('/stats'));
    expect(await text(sw.fetchAs('/report'))).toBe(pageOf('/report'));
  });

  it('is the calendar for the «Start a shift» shortcut, whose query names no other file', async () => {
    const sw = await offlineAfterInstall();

    expect(await text(sw.fetchAs('/dashboard?action=start'))).toBe(pageOf('/dashboard'));
  });

  it('is the calendar, never the landing, for a page nobody kept', async () => {
    const sw = await offlineAfterInstall();

    expect(await text(sw.fetchAs('/compare'))).toBe(pageOf('/dashboard'));

    for (const asked of sw.asked) expect(asked, 'the fallback is looked up by an address with a slash').not.toMatch(/.\/$/);
  });

  it('is a page of words, in the browser’s language, when nothing was kept at all', async () => {
    for (const [languages, words] of [
      [['ru-RU'], 'Нет сети'],
      [['uk-UA', 'ru'], 'Немає мережі'],
      [['de-DE'], 'No connection'],
    ] as const) {
      const sw = worker({ languages: [...languages] });

      sw.offline();

      const answer = sw.fetchAs('/stats');

      expect(answer).toBeDefined();

      const response = await answer!;

      expect(response.headers.get('Content-Type')).toMatch(/^text\/html/);
      expect(await response.text()).toContain(`<h1>${words}</h1>`);
    }
  });

  it('still fails a read of the API nobody kept, so the app can say it is offline', async () => {
    const sw = await offlineAfterInstall();

    await expect(sw.fetchAs('/shifter/v1/days', 'cors')).rejects.toThrow();
  });

  it('keeps a page met online by its own address, query and all, for the next time', async () => {
    const sw = worker();

    await sw.install();
    expect(await text(sw.fetchAs('/compare?from=2026-01'))).toBe(pageOf('/compare'));

    sw.offline();

    expect(await text(sw.fetchAs('/compare'))).toBe(pageOf('/compare'));
  });
});

describe('a notification tapped', () => {
  it.each(own.own)('opens %j, a path of the app’s own', async (path) => {
    expect(await worker().click(path)).toBe(path);
  });

  it.each(own.not_own)('opens the calendar instead of %j', async (path) => {
    expect(await worker().click(path)).toBe('/dashboard');
  });

  it('opens the web’s own page for a screen only the phone has', async () => {
    // Replies to somebody's listing are sent to /my-listings, the phone's
    // screen; on the web they are a tab of /gigs.
    expect(await worker().click('/my-listings')).toBe('/gigs?view=mine');
    expect(exported('/my-listings')).toBe(false);
  });

  it('opens the calendar when it names nothing', async () => {
    expect(await worker().click(undefined)).toBe('/dashboard');
    expect(await worker().click(42)).toBe('/dashboard');
  });
});
