/**
 * The offline shell, versioned so it can die.
 *
 * The legacy worker survived three deploys because nothing in it ever
 * changed; this one carries a build stamp in its cache names, and on every
 * activation it deletes every cache that is not its own vintage. A deploy
 * rewrites the stamp, the browser sees new bytes, installs, skips waiting,
 * claims the clients and sweeps the old caches — death by version, by
 * construction.
 *
 * Caching policy, deliberately boring:
 *  - hashed build assets: cache-first (their names ARE their versions);
 *  - pages and API GETs: network-first, cache as the fallback for the
 *    basement where half of every shift is worked;
 *  - a read sent no-store: straight through, never answered from here. It is
 *    about to decide a write, and failing is what tells that write to wait;
 *  - a shared roster at /r/: straight through, so a link turned off is off
 *    for somebody with this worker too;
 *  - anything that is not GET: straight through, never cached — the offline
 *    QUEUE owns writes, and a cache pretending a PUT happened would be the
 *    silent merge this app refuses everywhere else.
 *
 * Offline, a page is answered by its own kept copy, then by the calendar's,
 * then by a page of words that needs nothing kept at all.
 *
 * A notification opens only a path of the app's own.
 */
const STAMP = '__BUILD__';
const SHELL = `shifter-shell-${STAMP}`;
const DATA = `shifter-data-${STAMP}`;

/*
 * The pages kept at install, by the addresses the server answers with them.
 *
 * The export writes dashboard.html, and the server rewrites /dashboard to it.
 * An address it had no file for was once answered with the landing page, and
 * every page here went into the cache by its slashed address that way: six
 * copies of the landing under the app's own addresses, and the app opened
 * offline as the landing, a blank page or an error in English. So: no
 * trailing slash, and no root. These are the first-level tabs, the money pages
 * under «More» and every shortcut in the manifest, which a test holds to the
 * navigation and the manifest.
 */
const SHELL_PATHS = ['/dashboard', '/login', '/schedule', '/gigs', '/payouts', '/stats', '/bank', '/report'];

/*
 * The copy of the API's answers is a copy of somebody's records, so it is
 * kept small and short-lived: the newest answers only, and none older than a
 * month is given out offline as if it were the record. Signing out empties it
 * altogether (see lib/auth/device.ts).
 */
const DATA_LIMIT = 400;
const DATA_AGE_MS = 30 * 24 * 60 * 60 * 1000;

/** When an answer was put away, written onto the copy itself. */
const KEPT_AT = 'x-shifter-kept-at';

/** Puts an answer away, then lets the oldest go past the limit. The cache lists its entries in the order they were last put. */
async function keepData(request, response) {
  try {
    const cache = await caches.open(DATA);
    const headers = new Headers(response.headers);

    headers.set(KEPT_AT, String(Date.now()));
    await cache.put(
      request,
      new Response(await response.blob(), { status: response.status, statusText: response.statusText, headers }),
    );

    const keys = await cache.keys();

    if (keys.length > DATA_LIMIT) {
      await Promise.all(keys.slice(0, keys.length - DATA_LIMIT).map((key) => cache.delete(key)));
    }
  } catch {
    // A copy not kept is a page that waits for the network, nothing worse.
  }
}

/** A kept answer still young enough to stand in for the server. One without a date was not kept by this worker. */
const fresh = (cached) => {
  const at = Number(cached.headers.get(KEPT_AT));

  return Number.isFinite(at) && at > 0 && Date.now() - at <= DATA_AGE_MS;
};

/** The calendar, which every page the shell never met falls back to. Opening it shows the app's own offline state. */
const FALLBACK = '/dashboard';

/** The build's own files a page names in its HTML: its scripts, its styles, the chunks its payload lists. */
const ASSETS = /\/_next\/static\/[^"'\s\\)]+/g;

self.addEventListener('install', (event) => {
  event.waitUntil(
    (async () => {
      const cache = await caches.open(SHELL);
      const taken = new Map();

      /** Each file once, however many pages name it. */
      const take = (asset) => {
        if (!taken.has(asset)) taken.set(asset, cache.add(asset));

        return taken.get(asset);
      };

      /*
       * A page kept without its scripts opens offline as Next's «This page
       * couldn't load». The scripts of a page the calendar links to on screen
       * arrive by themselves, prefetched; the ones under «More», /stats among
       * them, never did. So each page brings the files its HTML names, and
       * is kept only once every one of them is: a page short of a file is
       * better answered by the calendar's shell. Most files are shared and
       * come once; the browser's own cache answers for the ones the page in
       * front of it has just loaded.
       */
      const keep = async (path) => {
        const response = await fetch(path);

        if (!response.ok) return;

        const html = await response.clone().text();
        const files = await Promise.allSettled([...new Set(html.match(ASSETS) ?? [])].map(take));

        if (files.every((file) => file.status === 'fulfilled')) await cache.put(path, response);
      };

      // Best-effort: an uncached page at install simply stays online-only.
      await Promise.allSettled(SHELL_PATHS.map(keep));
      await self.skipWaiting();
    })(),
  );
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    (async () => {
      const keys = await caches.keys();

      await Promise.all(
        keys
          .filter((key) => key !== SHELL && key !== DATA)
          .map((key) => caches.delete(key)),
      );
      await self.clients.claim();
    })(),
  );
});

self.addEventListener('fetch', (event) => {
  const request = event.request;

  if (request.method !== 'GET') return;

  const url = new URL(request.url);

  if (url.origin !== self.location.origin) return;

  // Hashed forever-assets: the name is the version.
  if (url.pathname.startsWith('/_next/static/') || url.pathname.startsWith('/icons/')) {
    event.respondWith(
      (async () => {
        const cached = await caches.match(request);

        if (cached) return cached;

        const response = await fetch(request);

        if (response.ok) {
          const cache = await caches.open(SHELL);

          void cache.put(request, response.clone());
        }

        return response;
      })(),
    );

    return;
  }

  // Auth is never cached: a token response replayed offline is a lie about
  // being signed in, and refresh must fail honestly.
  if (url.pathname.startsWith('/shifter/v1/auth/')) return;

  // The server's word or nothing: an old copy answered offline would pass for
  // it, and a clock would write a whole day on top.
  if (request.cache === 'no-store') return;

  // A navigation is not sent no-store, and cache.put below does not read the
  // header the page answers with. Kept here, a roster would go on opening
  // offline after its owner killed the link.
  if (url.pathname.startsWith('/r/')) return;

  // A listing's photo has an address of its own that the server says never
  // changes, so the browser's own cache keeps it for a year. Kept here too,
  // a board's worth of pictures would push out of the four hundred answers
  // the very records this copy is for.
  if (url.pathname.startsWith('/shifter/v1/gigs/photos/')) return;

  const isApi = url.pathname.startsWith('/shifter/v1/');
  const isPage = request.mode === 'navigate';

  if (!isApi && !isPage) return;

  event.respondWith(
    (async () => {
      try {
        const response = await fetch(request);

        if (response.ok) {
          if (isApi) void keepData(request, response.clone());
          else void (await caches.open(SHELL)).put(request, response.clone());
        }

        return response;
      } catch {
        // A page is the same file whatever its query says: the shortcut that
        // opens /dashboard?action=start is dashboard.html, which is kept as
        // /dashboard. A read of the API is not, so its query still counts.
        const cached = await caches.match(request, { ignoreVary: true, ignoreSearch: isPage });

        if (cached && (isPage || fresh(cached))) return cached;

        if (!isPage) throw new Error('offline and uncached');

        // A page the shell never met: fall back to the calendar shell so
        // the app can boot and show its own offline state.
        const shell = await caches.match(FALLBACK);

        if (shell) return shell;

        // Nothing kept at all, as on a first visit cut short: words rather
        // than the browser's own error, or a blank page.
        return offlinePage();
      }
    })(),
  );
});

/** What the page that stands in for one never kept says, in the language the browser asks for, as the app guesses it on a first visit. */
const OFFLINE_WORDS = {
  en: {
    title: 'No connection',
    text: 'This page is not saved on this device yet. It will open once the network is back.',
    again: 'Try again',
  },
  ru: {
    title: 'Нет сети',
    text: 'Эта страница ещё не сохранена на устройстве. Она откроется, когда появится сеть.',
    again: 'Попробовать снова',
  },
  uk: {
    title: 'Немає мережі',
    text: 'Ця сторінка ще не збережена на пристрої. Вона відкриється, коли з’явиться мережа.',
    again: 'Спробувати знову',
  },
};

/** The page itself: no script, nothing fetched, so it shows with nothing kept at all. A link to its own address is the retry. */
function offlinePage() {
  const spoken = (self.navigator?.languages ?? [self.navigator?.language ?? ''])
    .map((tag) => String(tag).slice(0, 2).toLowerCase())
    .find((tag) => tag === 'ru' || tag === 'uk');
  const lang = spoken ?? 'en';
  const words = OFFLINE_WORDS[lang];

  const html = `<!doctype html>
<html lang="${lang}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>${words.title} · Shifter</title>
<style>
:root { --bg: #f4f2ed; --text: #17181c; --faint: #5d5f66; --border: #d6d2c8; color-scheme: light dark; }
@media (prefers-color-scheme: dark) { :root { --bg: #17181c; --text: #ecebe8; --faint: #a3a5ab; --border: #34363d; } }
body { margin: 0; min-height: 100dvh; display: grid; place-items: center; background: var(--bg); color: var(--text);
  font: 16px/1.5 Inter, system-ui, -apple-system, 'Segoe UI', sans-serif; }
main { max-width: 26rem; padding: 1.5rem 1rem; }
h1 { margin: 0 0 0.5rem; font-size: 1.5rem; font-weight: 800; letter-spacing: -0.02em; }
p { margin: 0 0 1.25rem; color: var(--faint); }
a { display: inline-block; padding: 0.6rem 1rem; border: 1px solid var(--border); border-radius: 0.6rem; color: inherit; text-decoration: none; font-weight: 600; }
</style>
</head>
<body>
<main>
<h1>${words.title}</h1>
<p>${words.text}</p>
<a href="">${words.again}</a>
</main>
</body>
</html>`;

  return new Response(html, {
    status: 503,
    headers: {
      'Content-Type': 'text/html; charset=utf-8',
      'Cache-Control': 'no-store',
      'Content-Security-Policy': "default-src 'none'; style-src 'unsafe-inline'",
    },
  });
}

/*
 * A path of the app's own, or null: the same rule as
 * shared/navigation/own-path.ts, which the sign-in page and the phone use.
 * This file is served as it is written, with nothing built into it, so the rule
 * is repeated here and held to the same cases, own-path.cases.json, by
 * web/tests/sw-shell.spec.ts.
 */
const hasWhatNoPathHolds = (text) => {
  for (let index = 0; index < text.length; index++) {
    const unit = text.charCodeAt(index);

    if (unit === 0x5c || unit < 0x20 || unit === 0x7f) return true;
  }

  return false;
};

const isOwn = (address) => {
  if (!address.startsWith('/') || hasWhatNoPathHolds(address)) return false;

  const steps = address.split(/[?#]/, 1)[0].split('/').slice(1);

  return steps.every(
    (step, index) => step !== '.' && step !== '..' && (step !== '' || index === steps.length - 1),
  );
};

const unescaped = (text) =>
  text.replace(/%([0-9a-fA-F]{2})/g, (_, hex) => String.fromCharCode(parseInt(hex, 16)));

function ownPath(target) {
  if (typeof target !== 'string') return null;

  let seen = target;

  while (isOwn(seen)) {
    const plain = unescaped(seen);

    if (plain === seen) return target;

    seen = plain;
  }

  return null;
}

self.addEventListener('push', (event) => {
  let data = { title: 'Shifter', body: '', url: '/dashboard' };

  try {
    data = { ...data, ...event.data.json() };
  } catch {
    // An unreadable payload still deserves a notification shell.
  }

  event.waitUntil(
    self.registration.showNotification(data.title, {
      body: data.body,
      icon: '/icons/icon-192.png',
      badge: '/icons/icon-192.png',
      data: { url: data.url },
    }),
  );
});

/**
 * The server sends one path to every device, and some name a screen of the
 * phone's app that the web keeps elsewhere. Opened as they are they would be
 * the web's «no such page».
 */
const ON_THE_WEB = { '/my-listings': '/gigs?view=mine' };

self.addEventListener('notificationclick', (event) => {
  event.notification.close();

  // Only our server sends these, and it sends only its own paths; this is the
  // guard for the day it sends something else by mistake.
  const path = ownPath(event.notification.data?.url) ?? '/dashboard';
  const url = ON_THE_WEB[path] ?? path;

  event.waitUntil(
    (async () => {
      const clients = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });

      for (const client of clients) {
        if ('focus' in client) {
          await client.focus();
          if ('navigate' in client) await client.navigate(url);

          return;
        }
      }

      await self.clients.openWindow(url);
    })(),
  );
});
