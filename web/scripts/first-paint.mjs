/**
 * What the exported HTML must carry before any script has run.
 *
 * Runs after `next build`, on out/. Two jobs:
 *
 * 1. Finish what the build cannot. The head script preloads the reader's
 *    dictionary, but the dictionaries' chunk names are hashed and only known
 *    now, so this writes them into each page's head as meta tags the script
 *    reads (DICTIONARY_META in src/components/layout/head-script.ts). Into
 *    the HTML around the payload, never into it: the payload is measured to
 *    the byte, and a page whose payload changed length does not start. The
 *    Ukrainian landing is drawn under the same root layout as every other
 *    page, whose <html> says Russian; its file is told otherwise here.
 *
 * 2. Check the result, so a page that goes back to an empty <body> is a red
 *    build rather than a white screen somebody measures months later: the
 *    landings in their language with their link cards, the sign-in form, the
 *    private pages' frame, and nothing that claims a fault before it knows.
 */
import { readFileSync, readdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), '..');
const OUT = path.join(ROOT, 'out');
const CHUNKS = path.join(OUT, '_next', 'static', 'chunks');

const META = 'shifter-dictionary-';

const failures = [];

/**
 * A few pairs from a dictionary's source, as the minifier writes them: keys
 * with a space in them stay quoted, and pairs without quotes or backslashes
 * read the same in the source and in the chunk.
 */
function samplePairs(lang) {
  const source = readFileSync(path.join(ROOT, 'src', 'lib', 'i18n', `dictionaries.${lang}.ts`), 'utf8');
  const pairs = [];

  for (const match of source.matchAll(/^ {2}'([^'\\"]+ [^'\\"]*)': '([^'\\"]+)',$/gm)) {
    pairs.push(`${JSON.stringify(match[1])}:${JSON.stringify(match[2])}`);

    if (pairs.length === 5) break;
  }

  return pairs;
}

/** The one chunk that holds a language's dictionary, by its words. */
function dictionaryChunk(lang) {
  const pairs = samplePairs(lang);

  if (pairs.length < 5) {
    failures.push(`dictionaries.${lang}.ts: could not read sample pairs from it`);

    return null;
  }

  const found = readdirSync(CHUNKS).filter((file) => {
    if (!file.endsWith('.js')) return false;

    const text = readFileSync(path.join(CHUNKS, file), 'utf8');

    return pairs.every((pair) => text.includes(pair));
  });

  if (found.length !== 1) {
    failures.push(`${lang} dictionary: expected one chunk holding it, found ${found.length}`);

    return null;
  }

  // Without its /_next/: see DICTIONARY_META for why.
  return `static/chunks/${found[0]}`;
}

/** The pages of the export. */
const PAGES = readdirSync(OUT).filter((file) => file.endsWith('.html'));

/* ==== 1. Finish ==== */

const chunks = { ru: dictionaryChunk('ru'), uk: dictionaryChunk('uk') };

if (chunks.ru !== null && chunks.uk !== null) {
  // Right after the charset, which must come first, and before the head
  // script that reads them. React leaves tags it did not draw in the head
  // alone.
  const metas = Object.entries(chunks)
    .map(([lang, href]) => `<meta name="${META}${lang}" content="${href}"/>`)
    .join('');

  for (const file of PAGES) {
    const full = path.join(OUT, file);
    const text = readFileSync(full, 'utf8');
    const charset = '<meta charSet="utf-8"/>';

    if (!text.includes(charset) || text.includes(`<meta name="${META}`)) {
      failures.push(`${file}: no place for the dictionaries' addresses, or they are already there`);
      continue;
    }

    let next = text.replace(charset, charset + metas);

    if (file === 'uk.html') next = next.replace('<html lang="ru"', '<html lang="uk"');

    writeFileSync(full, next);
  }
}

/* ==== 2. Check ==== */

const html = (name) => readFileSync(path.join(OUT, `${name}.html`), 'utf8');

/** What a reader without scripts sees of a page: its body's text. */
const visible = (page) =>
  page
    .slice(page.indexOf('<body'))
    .replace(/<script[\s\S]*?<\/script>/g, '')
    .replace(/<style[\s\S]*?<\/style>/g, '')
    .replace(/<[^>]+>/g, ' ')
    .replace(/&nbsp;/g, ' ')
    .replace(/\s+/g, ' ');

const expect = (name, ok, what) => {
  if (!ok) failures.push(`${name}.html: ${what}`);
};

for (const file of PAGES) {
  const page = readFileSync(path.join(OUT, file), 'utf8');
  const name = file.slice(0, -5);

  for (const lang of ['ru', 'uk']) {
    const meta = page.indexOf(`<meta name="${META}${lang}"`);

    expect(name, meta !== -1 && meta < page.indexOf('<script'), `no ${lang} dictionary address ahead of the head script`);
  }
}

const LANDINGS = {
  index: { lang: 'ru', heading: 'Вы работаете смену.' },
  uk: { lang: 'uk', heading: 'Ви працюєте зміну.' },
};

for (const [name, want] of Object.entries(LANDINGS)) {
  const page = html(name);
  const heading = page.match(/<h1[^>]*>([\s\S]*?)<\/h1>/)?.[1].replace(/<[^>]+>/g, ' ') ?? '';

  expect(name, page.includes(`<html lang="${want.lang}"`), `<html> does not say lang="${want.lang}"`);
  expect(name, heading.includes(want.heading), `no <h1> «${want.heading}»`);
  expect(name, /<meta name="description" content="[^"]*[а-яіїєґ][^"]*"/i.test(page), 'no description in its language');

  for (const tag of ['og:title', 'og:description', 'og:image']) {
    expect(name, page.includes(`property="${tag}"`), `no ${tag}`);
  }

  expect(name, !page.includes('id="prepaint"'), 'drawn as an app page, not as the landing');
}

const login = html('login');
const loginText = visible(login);

expect('login', /<form[\s>]/.test(login) && /<input[\s>]/.test(login), 'no sign-in form in the HTML');
expect('login', loginText.includes('Войти') && loginText.includes('Пароль'), 'no visible heading and fields');

expect('dashboard', html('dashboard').includes('data-wordless'), 'no frame of the app in the HTML');

expect('status', !visible(html('status')).includes('Есть проблемы'), 'claims a fault before it has asked');

for (const name of PAGES.map((file) => file.slice(0, -5))) {
  if (name in LANDINGS) continue;

  expect(name, html(name).includes('id="prepaint"'), 'not drawn into the HTML');
}

if (failures.length > 0) {
  console.error('First paint:\n' + failures.join('\n'));
  process.exit(1);
}

console.log(`First paint: dictionaries ${chunks.ru} and ${chunks.uk}; every page drawn into its HTML.`);
