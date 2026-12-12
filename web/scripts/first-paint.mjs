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
 *    The pages are drawn in Russian, and a reader of Ukrainian or English
 *    would wait for the app and the whole of their dictionary before seeing
 *    any of them. So each page also gets its critical dictionary: the
 *    translations of the very strings in its HTML, matched against the app's
 *    dictionaries, which the head script puts in place before the page is
 *    first shown (PREPAINT_WORDS in head-script.ts).
 *
 * 2. Check the result, so a page that goes back to an empty <body> is a red
 *    build rather than a white screen somebody measures months later: the
 *    landings in their language with their link cards, the sign-in form, the
 *    private pages' frame, and nothing that claims a fault before it knows;
 *    and that the pages a stranger opens first carry their words in every
 *    language.
 */
import { readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { registerHooks } from 'node:module';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), '..');
const OUT = path.join(ROOT, 'out');
const CHUNKS = path.join(OUT, '_next', 'static', 'chunks');

const META = 'shifter-dictionary-';
const WORDS = 'shifter-prepaint-words';

/*
 * The app's dictionaries, read from their source: Node strips the types
 * itself, and the one alias they import through (to shared/) is resolved
 * here as tsconfig.json resolves it.
 */
registerHooks({
  resolve(specifier, context, next) {
    const shared = specifier === '@/lib/i18n/uk-common' ? path.join(ROOT, '..', 'shared', 'i18n', 'uk-common.ts') : null;
    const found = next(shared === null ? specifier : pathToFileURL(shared).href, context);

    return found.url.endsWith('.ts') ? { ...found, format: 'module-typescript' } : found;
  },
});

const dictionary = async (lang) =>
  (await import(pathToFileURL(path.join(ROOT, 'src', 'lib', 'i18n', `dictionaries.${lang}.ts`)).href)).default;

const RU = await dictionary('ru');
const UK = await dictionary('uk');

/** Each Russian string to the keys — the English — it is the translation of. */
const KEYS = new Map();

for (const [key, value] of Object.entries(RU)) KEYS.set(value, [...(KEYS.get(value) ?? []), key]);

/** Big enough for a form and its labels, small enough that no page pays for a long one. */
const WORDS_LIMIT = 6 * 1024;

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

/** The text of HTML as the browser reads it into the document. */
const decode = (text) =>
  text
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&#x27;/g, "'")
    .replace(/&nbsp;/g, '\u00a0')
    .replace(/&amp;/g, '&');

/** The page the build drew, the box Boot keeps it in: from its opening tag to the one that closes it. */
function prepaintBox(page) {
  const start = page.indexOf('<div id="prepaint"');

  if (start === -1) return null;

  const tags = /<\/?div\b[^>]*>/g;
  let depth = 0;

  tags.lastIndex = start;

  for (let tag = tags.exec(page); tag !== null; tag = tags.exec(page)) {
    depth += tag[0][1] === '/' ? -1 : 1;

    if (depth === 0) return page.slice(start, tag.index + tag[0].length);
  }

  return null;
}

const CYRILLIC = /[\u0400-\u04ff]/;

/** The attributes the head script translates; the same four as SPEAK in head-script.ts. */
const SPOKEN = new Set(['placeholder', 'aria-label', 'title', 'alt']);

/**
 * Every string of the box a reader sees or hears, whole, as the head script
 * will meet it: text between tags, and the attributes it reads. Russian in
 * any other attribute is a string it would leave as it is, so it is returned
 * under `stuck`, and the page goes without words rather than half in Russian.
 */
function strings(box) {
  const found = [];
  const stuck = [];

  for (const piece of box.replace(/<!--[\s\S]*?-->/g, '<>').split(/<[^>]*>/)) found.push(decode(piece).trim());

  for (const [, name, value] of box.matchAll(/\s([\w:-]+)="([^"]*)"/g)) {
    const text = decode(value).trim();

    if (SPOKEN.has(name)) found.push(text);
    else if (CYRILLIC.test(text)) stuck.push(`${name}="${text}"`);
  }

  return { found: [...new Set(found.filter((each) => each !== ''))], stuck };
}

/** Per page, the strings of its box that kept a language from having its words: for the checks below. */
const UNMATCHED = new Map();

/**
 * The page's critical dictionary, as the JSON the head script reads (null if
 * it has none), and the strings that kept a language out of it.
 *
 * A Russian string can translate more than one key (both 'Create' and 'Create
 * one' are «Создать»), and the keys can differ in another language. Then the
 * key is the one the page's own scripts name: a string the page drew came
 * from a key its code holds. Where that still leaves a choice, the language
 * goes without, and its readers wait for the app as before.
 */
function prepaintWords(page) {
  const box = prepaintBox(page);

  if (box === null) return { json: null, unmatched: { uk: [], en: [] } };

  const scripts = [...page.matchAll(/<script\b[^>]*\bsrc="\/_next\/([^"]+\.js)"/g)]
    .map(([, file]) => readFileSync(path.join(OUT, '_next', file), 'utf8'))
    .join('\n');
  const named = (key) => [JSON.stringify(key), `'${key}'`, `\`${key}\``].some((form) => scripts.includes(form));

  const { found, stuck } = strings(box);
  const words = { uk: {}, en: {} };
  const unmatched = { uk: [...stuck], en: [...stuck] };
  let any = false;

  for (const text of found) {
    const cyrillic = CYRILLIC.test(text);
    const keys = KEYS.get(text) ?? [];

    if (keys.length === 0) {
      // Not the app's words: a name, an address, a number. Unless it is in
      // Russian, which nobody but a Russian reader should be shown.
      if (cyrillic) for (const lang of ['uk', 'en']) unmatched[lang].push(text);

      continue;
    }

    any = true;

    /** What the string says in a language: the same whichever key it came from, or the same among the keys the page names. */
    const say = (translate) => {
      for (const candidates of [keys, keys.filter(named)]) {
        const said = new Set(candidates.map(translate));

        if (said.size === 1) return [...said][0];
      }

      return undefined;
    };

    for (const [lang, translate] of [
      ['uk', (key) => UK[key] ?? key],
      ['en', (key) => key],
    ]) {
      const said = say(translate);

      if (said !== undefined) words[lang][text] = said;
      else if (cyrillic) unmatched[lang].push(text);
    }
  }

  const languages = Object.fromEntries(Object.entries(words).filter(([lang]) => unmatched[lang].length === 0));

  if (!any || Object.keys(languages).length === 0) return { json: null, unmatched };

  // Safe inside <script>: nothing in it can close the tag.
  const json = JSON.stringify(languages).replace(/</g, '\\u003c');

  return { json: Buffer.byteLength(json) <= WORDS_LIMIT ? json : null, unmatched };
}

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

    const words = prepaintWords(text);

    // The words go last in the head, after the head script, which reads them
    // only once the document is in. Not ahead of it: hydrating the head,
    // React takes the first <script> it meets for the one the layout drew.
    // Replaced through functions, so a `$` in a translation is only a `$`.
    let next = text.replace(charset, () => charset + metas);

    if (words.json !== null) {
      const block = `<script type="application/json" id="${WORDS}">${words.json}</script>`;

      next = next.replace('</head>', () => `${block}</head>`);
    }

    UNMATCHED.set(file, words.unmatched);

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

expect('join', visible(html('join')).includes('Вас зовут в команду'), 'no invitation in the HTML');
expect('reset', /<input[^>]*type="password"/.test(html('reset')) && visible(html('reset')).includes('Новый пароль'), 'no new-password form in the HTML');

/** The words a page carries for the readers it was not drawn for, as the head script reads them. */
const wordsOf = (name) => {
  const block = html(name).match(new RegExp(`<script type="application/json" id="${WORDS}">([^<]*)</script>`))?.[1];

  return block === undefined ? {} : JSON.parse(block);
};

// The pages a stranger opens first, from a link or a letter: each shown in
// Ukrainian and in English as soon as it is in Russian. A string added to one
// of them that the dictionaries do not have, or have twice over, stops here
// rather than as a page that waits for the app for that one reader. Not the
// sign-up page in English: its heading and its button are one Russian phrase
// and two English ones, so the English reader waits for the app there.
const FIRST = { login: ['uk', 'en'], register: ['uk'], reset: ['uk', 'en'], join: ['uk', 'en'], 404: ['uk', 'en'] };

for (const [name, languages] of Object.entries(FIRST)) {
  const words = wordsOf(name);
  const page = html(name);

  expect(name, page.indexOf(`id="${WORDS}"`) > page.indexOf('<script>'), 'its words ahead of the head script, where React would take them for it');

  for (const lang of languages) {
    const missing = UNMATCHED.get(`${name}.html`)?.[lang] ?? [];
    const why =
      missing.length > 0
        ? `not in the dictionaries, or there more than once: ${missing.map((text) => `«${text}»`).join(', ')}`
        : 'nothing in it is the app’s words, or they are over the size limit';

    expect(name, words[lang] !== undefined, `no ${lang} words for the page the build drew — ${why}`);
  }
}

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
