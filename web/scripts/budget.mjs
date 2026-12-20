/**
 * The performance budget, enforced where it is spent.
 *
 * Every exported page lists the scripts it loads; this sums their raw bytes
 * and fails the build when a page grows past its allowance. The numbers are
 * deliberately snug — about 15% over each page's weight when they were last
 * set — so a stray library import shows up as a red build instead of as a
 * slower phone.
 *
 * What is counted is what a current browser fetches before the page is drawn:
 *
 * - the page's own scripts, without the one marked noModule. That is the
 *   polyfill for browsers too old for modules, a hundred-odd kilobytes no
 *   browser the app supports downloads; counting it made every page look
 *   110 kB heavier than it is.
 * - the dictionary. The app draws nothing in Russian or Ukrainian until its
 *   dictionary is in, and it is fetched by the page's code rather than named
 *   in its HTML, so it has a line of its own below. The pages that need it
 *   show their weight with it beside their own.
 *
 * Not counted: the chunks Next fetches ahead for the pages a link points to.
 * They are not in a page's HTML and arrive after it is drawn.
 *
 * Raw bytes decide, because they are what the phone parses; the gzip column
 * beside them is what crosses the network.
 */
import { readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';

const OUT = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'out');

// Bytes of JavaScript each page may load: its weight plus 15% when the lines
// were last set. There is no default on purpose — a new page fails until
// somebody grants it a line here, which is the moment its weight becomes a
// decision.
const BUDGETS = {
  '404': 565_248,
  '_not-found': 565_248,
  'account': 844_800,
  'assistant': 808_960,
  'bank': 1_002_496,
  'compare': 817_152,
  'contract': 801_792,
  'cv': 808_960,
  'dashboard': 1_202_176,
  'gigs': 863_232,
  'index': 656_384,
  'join': 576_512,
  'login': 683_008,
  'payouts': 888_832,
  'payslip': 802_816,
  'register': 681_984,
  'report': 851_968,
  'reset': 587_776,
  'roadmap': 589_824,
  // The tightest line: it carried a little over 15% less room than the rest
  // even before, and when the lines were set again it kept what it had. The
  // frame the private pages show before the session is checked, and the box
  // that holds the page the build drew and hands it over without a second
  // entrance, ride with every page (+2 kB). So do the calendar's strokes
  // going day by day into the offline queue when there is no network, and the
  // build every request names (+4 kB). And somebody holding more than one
  // position: the chips that pick several, the day's own position in the
  // editor and the cell, and the rules that move days between them (+4 kB).
  'roster': 782_336,
  'schedule': 889_856,
  'stats': 925_696,
  'status': 593_920,
  'team': 813_056,
  // The landing in Ukrainian: the same page as 'index' with the other
  // language's words, which arrive in the HTML rather than in a script.
  'uk': 656_384,
  'webhooks': 815_104,
  'whats-new': 802_816,
  'wrapped': 870_400,
};

// The heavier of the Russian and Ukrainian dictionaries, which grow with
// every feature: its weight plus 15%.
const DICTIONARY_BUDGET = 274_432;

// The landings carry their own words and never load the app's dictionary.
const LANDINGS = new Set(['index', 'uk']);

const failures = [];
const rows = [];

const kb = (bytes) => Math.round(bytes / 1024);

/** A file of the export: its raw size and its size gzipped. */
const weigh = (source) => {
  const bytes = readFileSync(path.join(OUT, source));

  return { raw: bytes.length, gzip: gzipSync(bytes).length };
};

/* The dictionaries: the head script's addresses for them, written into every page by scripts/first-paint.mjs. */
const sample = readFileSync(path.join(OUT, 'login.html'), 'utf8');
const dictionaries = ['ru', 'uk'].map((lang) => {
  const source = sample.match(new RegExp(`<meta name="shifter-dictionary-${lang}" content="([^"]+)"`))?.[1];

  if (source === undefined) {
    console.error(`No ${lang} dictionary named in login.html: did scripts/first-paint.mjs run after the build?`);
    process.exit(1);
  }

  return { lang, ...weigh(`/_next/${source}`) };
});
const dictionary = dictionaries.reduce((heavier, each) => (each.raw > heavier.raw ? each : heavier));

if (dictionary.raw > DICTIONARY_BUDGET) {
  failures.push(`dictionary (${dictionary.lang}): ${kb(dictionary.raw)} kB > ${kb(DICTIONARY_BUDGET)} kB`);
}

for (const file of readdirSync(OUT)) {
  if (!file.endsWith('.html')) continue;

  const name = file.replace(/\.html$/, '');
  const html = readFileSync(path.join(OUT, file), 'utf8');
  const sources = new Set();

  for (const [, attributes] of html.matchAll(/<script\b([^>]*)>/g)) {
    const source = attributes.match(/\bsrc="(\/_next\/[^"]+\.js)"/)?.[1];

    if (source === undefined || /\bnomodule\b/i.test(attributes)) continue;

    sources.add(source);
  }

  let raw = 0;
  let gzip = 0;

  for (const source of sources) {
    const weight = weigh(source);

    raw += weight.raw;
    gzip += weight.gzip;
  }

  const budget = BUDGETS[name];

  if (budget === undefined) {
    failures.push(`${name}: new page — grant it a budget line in scripts/budget.mjs`);
    continue;
  }

  const withWords = LANDINGS.has(name) ? null : raw + dictionary.raw;

  rows.push({ page: name, raw, gzip, budget, withWords });

  if (raw > budget) failures.push(`${name}: ${kb(raw)} kB > ${kb(budget)} kB`);
}

rows.sort((a, b) => b.raw - a.raw);

console.log('  raw / budget     gzip   with dictionary');

for (const row of rows.slice(0, 8)) {
  const words = row.withWords === null ? '' : `${String(kb(row.withWords)).padStart(5)} kB`;

  console.log(
    `${String(kb(row.raw)).padStart(5)} / ${String(kb(row.budget)).padStart(4)} kB  ${String(kb(row.gzip)).padStart(4)} kB  ${words}  ${row.page}`,
  );
}

for (const each of dictionaries) {
  console.log(
    `${String(kb(each.raw)).padStart(5)} / ${String(kb(DICTIONARY_BUDGET)).padStart(4)} kB  ${String(kb(each.gzip)).padStart(4)} kB            dictionary (${each.lang})`,
  );
}

if (failures.length > 0) {
  console.error('\nOver budget:\n' + failures.join('\n'));
  process.exit(1);
}

console.log(`\nAll ${rows.length} pages and the dictionaries within budget.`);
