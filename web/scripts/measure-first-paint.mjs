/**
 * How long a first visit waits for its first frame, measured the way it is lived.
 *
 *   node scripts/measure-first-paint.mjs [site] [runs]
 *
 * `site` is a running server with the export in its wwwroot (default
 * http://localhost:5208), `runs` the runs per case (default 5). Each case is
 * a page in a browser language, opened with a cold cache and no service
 * worker on a slow phone: the CPU four times slower, 150 ms of latency,
 * 1.6 Mbit/s down. The median first contentful paint and largest contentful
 * paint are printed per case.
 *
 * The site is reached through a small proxy that compresses as Caddy does in
 * production (`encode zstd gzip`, here gzip). Kestrel alone sends the files
 * as they are, and timings measured that way come out about twice as long
 * as anybody's phone sees.
 *
 * By hand or at night rather than in CI: on a shared runner the numbers
 * wander more than the differences they are meant to show.
 */
import http from 'node:http';
import { gzipSync } from 'node:zlib';

import { chromium } from '@playwright/test';

const SITE = new URL(process.argv[2] ?? 'http://localhost:5208');
const RUNS = Number(process.argv[3] ?? 5);

const CASES = [
  ['/', 'ru-RU'],
  ['/', 'en-US'],
  ['/uk', 'uk-UA'],
  ['/login', 'ru-RU'],
  ['/login', 'uk-UA'],
  ['/login', 'en-US'],
  ['/join?code=ABC123', 'ru-RU'],
  ['/join?code=ABC123', 'uk-UA'],
  ['/reset?token=x', 'ru-RU'],
  ['/reset?token=x', 'uk-UA'],
];

const COMPRESSIBLE = /^(text\/|application\/(javascript|json|manifest\+json|xml)|image\/svg)/;

/** The site, compressed on the way out. */
const proxy = http.createServer((request, response) => {
  const upstream = http.request(
    { host: SITE.hostname, port: SITE.port, path: request.url, method: request.method, headers: { ...request.headers, host: SITE.host, 'accept-encoding': 'identity' } },
    (answer) => {
      const chunks = [];

      answer.on('data', (chunk) => chunks.push(chunk));
      answer.on('end', () => {
        const body = Buffer.concat(chunks);
        const headers = { ...answer.headers };
        const zip = COMPRESSIBLE.test(String(headers['content-type'] ?? '')) && /\bgzip\b/.test(String(request.headers['accept-encoding'] ?? ''));
        const sent = zip ? gzipSync(body) : body;

        delete headers['transfer-encoding'];
        headers['content-length'] = String(sent.length);

        if (zip) headers['content-encoding'] = 'gzip';

        response.writeHead(answer.statusCode ?? 502, headers);
        response.end(sent);
      });
    },
  );

  upstream.on('error', () => {
    response.writeHead(502);
    response.end();
  });

  request.pipe(upstream);
});

await new Promise((resolve) => proxy.listen(0, '127.0.0.1', resolve));

const base = `http://127.0.0.1:${proxy.address().port}`;
const browser = await chromium.launch();

/** One cold visit: the first contentful paint and the largest, in milliseconds. */
async function visit(path, locale) {
  const context = await browser.newContext({ locale, serviceWorkers: 'block', viewport: { width: 390, height: 844 } });
  const page = await context.newPage();
  const cdp = await context.newCDPSession(page);

  // A fresh context is the cold cache. Not the switch that turns the cache
  // off: under it a preloaded file is fetched again by the script that
  // wanted it, which no real first visit does.
  await cdp.send('Network.enable');
  await cdp.send('Network.emulateNetworkConditions', {
    offline: false,
    latency: 150,
    downloadThroughput: (1.6 * 1024 * 1024) / 8,
    uploadThroughput: (750 * 1024) / 8,
  });
  await cdp.send('Emulation.setCPUThrottlingRate', { rate: 4 });

  await page.addInitScript(() => {
    window.__lcp = 0;
    new PerformanceObserver((list) => {
      for (const entry of list.getEntries()) window.__lcp = entry.startTime;
    }).observe({ type: 'largest-contentful-paint', buffered: true });
  });

  await page.goto(base + path, { waitUntil: 'load' });
  await page.waitForTimeout(1500);

  const timings = await page.evaluate(() => ({
    fcp: performance.getEntriesByName('first-contentful-paint')[0]?.startTime ?? NaN,
    lcp: window.__lcp,
  }));

  await context.close();

  return timings;
}

const median = (values) => {
  const sorted = [...values].sort((a, b) => a - b);

  return sorted[Math.floor(sorted.length / 2)];
};

console.log(`${RUNS} cold runs each through gzip; CPU ×4, 150 ms, 1.6 Mbit/s\n`);
console.log('page                language   FCP ms   LCP ms');

for (const [path, locale] of CASES) {
  const runs = [];

  for (let run = 0; run < RUNS; run += 1) runs.push(await visit(path, locale));

  console.log(
    `${path.padEnd(19)} ${locale.padEnd(9)} ${String(Math.round(median(runs.map((run) => run.fcp)))).padStart(6)}   ${String(Math.round(median(runs.map((run) => run.lcp)))).padStart(6)}`,
  );
}

await browser.close();
proxy.close();
