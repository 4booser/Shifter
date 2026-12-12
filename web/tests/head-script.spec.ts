import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { afterEach, describe, expect, it, vi } from 'vitest';

import { LANDING_PATHS } from '../src/components/landing/paths';
import { DICTIONARY_META, PREPAINT_WORDS, headScript } from '../src/components/layout/head-script';
import { PRERENDER_LANGUAGE } from '../src/lib/settings/settings';

const CHUNKS = { ru: 'static/chunks/ru-words.js', uk: 'static/chunks/uk-words.js' };
const PRELOADS = { ru: '/_next/static/chunks/ru-words.js', uk: '/_next/static/chunks/uk-words.js' };

/** A node of the pretend document: text, or an element with attributes and children. */
type Fake = { nodeType: 3; data: string } | FakeElement;

interface FakeElement {
  nodeType: 1;
  tagName: string;
  attributes: Record<string, string>;
  childNodes: Fake[];
  getAttribute: (name: string) => string | null;
  setAttribute: (name: string, value: string) => void;
}

const text = (data: string): Fake => ({ nodeType: 3, data });

function element(tagName: string, attributes: Record<string, string>, ...childNodes: Fake[]): FakeElement {
  return {
    nodeType: 1,
    tagName,
    attributes,
    childNodes,
    getAttribute: (name) => attributes[name] ?? null,
    setAttribute: (name, value) => {
      attributes[name] = value;
    },
  };
}

/** What a reader sees of a pretend element: its text, joined, and the attributes the head script reads. */
function read(node: Fake): string {
  if (node.nodeType === 3) return node.data;

  const said = ['placeholder', 'aria-label', 'title', 'alt'].map((name) => node.attributes[name]).filter((value) => value !== undefined);

  return [...said.map((value) => `[${value}]`), ...node.childNodes.map(read)].join('');
}

/** The sign-in card as the build draws it: Russian, the spaces React leaves around a word, a field with a placeholder. */
const signIn = () =>
  element(
    'DIV',
    { id: 'prepaint' },
    element('H1', {}, text('Войти')),
    element('P', {}, text('Логин'), text(' '), text('· необязательно')),
    element('INPUT', { placeholder: 'Пароль' }),
    element('SPAN', {}, text('Shifter')),
  );

const SIGN_IN_WORDS = {
  uk: { Войти: 'Увійти', Логин: 'Логін', '· необязательно': '· необов’язково', Пароль: 'Пароль' },
  en: { Войти: 'Sign in', Логин: 'Login', '· необязательно': '· optional', Пароль: 'Password' },
};

interface Visit {
  path?: string;
  /** What localStorage holds under shifter.settings, as written. */
  stored?: string;
  languages?: string[];
  /** Whether the build wrote the dictionaries' addresses into the page. */
  stamped?: boolean;
  /** The page the build drew, in its #prepaint, and the words the build wrote beside it (as JSON). */
  box?: FakeElement;
  words?: string;
}

/** Runs the head script against a pretend browser, lets the HTML finish, and says what it did to the document. */
function run({ path = '/login', stored, languages = ['en-GB'], stamped = true, box, words }: Visit) {
  const attributes: Record<string, string> = {};
  const loaded: (() => void)[] = [];
  const appended: { rel: string; as: string; href: string }[] = [];
  const root = {
    lang: 'ru',
    dataset: {} as Record<string, string>,
    style: { setProperty: () => undefined },
    setAttribute: (name: string, value: string) => {
      attributes[name] = value;
    },
    removeAttribute: (name: string) => {
      delete attributes[name];
    },
  };

  const document = {
    documentElement: root,
    addEventListener: (event: string, listener: () => void) => {
      if (event === 'DOMContentLoaded') loaded.push(listener);
    },
    getElementById: (id: string) => {
      if (id === 'prepaint') return box ?? null;
      if (id === PREPAINT_WORDS && words !== undefined) return { textContent: words };

      return null;
    },
    head: { appendChild: (link: { rel: string; as: string; href: string }) => appended.push(link) },
    createElement: () => ({ rel: '', as: '', href: '' }),
    querySelector: (selector: string) => {
      const lang = selector.match(new RegExp(`name="${DICTIONARY_META}(\\w+)"`))?.[1] as 'ru' | 'uk' | undefined;

      if (!stamped || lang === undefined) return null;

      return { getAttribute: () => CHUNKS[lang] };
    },
  };

  new Function('window', 'addEventListener', 'localStorage', 'navigator', 'document', 'location', 'matchMedia', headScript())(
    {},
    () => undefined,
    { getItem: (key: string) => (key === 'shifter.settings' ? (stored ?? null) : null) },
    { languages, language: languages[0] },
    document,
    { pathname: path },
    () => ({ matches: false }),
  );

  for (const listener of loaded) listener();

  return {
    lang: root.lang,
    covered: attributes['data-prepaint'] === 'covered',
    preloads: appended.map((link) => link.href),
    page: box === undefined ? '' : read(box),
  };
}

describe('the script in the head of every page', () => {
  it('starts the reader’s dictionary beside the page’s own scripts', () => {
    expect(run({ languages: ['ru-RU'] }).preloads).toEqual([PRELOADS.ru]);
    expect(run({ languages: ['uk-UA', 'ru'] }).preloads).toEqual([PRELOADS.uk]);
    expect(run({ languages: ['de-DE'], stored: JSON.stringify({ language: 'uk' }) }).preloads).toEqual([PRELOADS.uk]);
  });

  it('fetches nothing for an English reader, on a landing, or where the build named no address', () => {
    expect(run({ languages: ['en-GB'] }).preloads).toEqual([]);
    expect(run({ languages: ['ru-RU'], stored: JSON.stringify({ language: 'en' }) }).preloads).toEqual([]);

    for (const path of [...Object.values(LANDING_PATHS), '/uk/']) {
      expect(run({ path, languages: ['ru-RU'] }).preloads).toEqual([]);
    }

    expect(run({ languages: ['ru-RU'], stamped: false }).preloads).toEqual([]);
  });

  it('names no file the service worker would keep for every reader', () => {
    // public/sw.js keeps, at install, every file of this shape a page's HTML
    // names; the dictionaries are the reader's own to fetch.
    const ASSETS = /\/_next\/static\/[^"'\s\\)]+/g;

    expect(headScript().match(ASSETS)).toBeNull();
    expect(readFileSync(join(__dirname, '../public/sw.js'), 'utf8')).toContain(String(ASSETS));
  });

  it('lays the page out and moves it the reader’s way before the app does', () => {
    const set: Record<string, string> = {};
    const root = { lang: '', dataset: {} as Record<string, string>, style: { setProperty: (name: string, value: string) => (set[name] = value) }, setAttribute: () => undefined };

    new Function('window', 'addEventListener', 'localStorage', 'navigator', 'document', 'location', 'matchMedia', headScript())(
      {},
      () => undefined,
      { getItem: () => JSON.stringify({ density: 'compact', reduceMotion: true, glass: true }) },
      { languages: ['ru-RU'] },
      { documentElement: root, querySelector: () => null },
      { pathname: '/login' },
      () => ({ matches: false }),
    );

    expect(root.dataset).toMatchObject({ density: 'compact', motion: 'reduced', glass: 'on' });
    expect(set['--motion']).toBe('0');
  });

  it('covers the page the build drew for anybody who does not read its language', () => {
    expect(PRERENDER_LANGUAGE).toBe('ru');
    expect(run({ languages: ['ru-RU'] })).toMatchObject({ lang: 'ru', covered: false });
    expect(run({ languages: ['uk-UA'] })).toMatchObject({ lang: 'uk', covered: true });
    expect(run({ languages: ['en-US'] })).toMatchObject({ lang: 'en', covered: true });
  });

  it('puts the page into the reader’s language with the words the build wrote beside it, and uncovers it', () => {
    const words = JSON.stringify(SIGN_IN_WORDS);

    expect(run({ languages: ['uk-UA'], box: signIn(), words })).toMatchObject({
      lang: 'uk',
      covered: false,
      page: 'УвійтиЛогін · необов’язково[Пароль]Shifter',
    });
    expect(run({ languages: ['en-US'], box: signIn(), words })).toMatchObject({
      lang: 'en',
      covered: false,
      page: 'Sign inLogin · optional[Password]Shifter',
    });

    // A Russian reader is shown the page as it was drawn.
    expect(run({ languages: ['ru-RU'], box: signIn(), words })).toMatchObject({ covered: false, page: 'ВойтиЛогин · необязательно[Пароль]Shifter' });
  });

  it('leaves the page covered where a Russian string has no translation, or the words are not there', () => {
    const { Пароль: _, ...withoutOne } = SIGN_IN_WORDS.uk;

    expect(run({ languages: ['uk-UA'], box: signIn(), words: JSON.stringify({ uk: withoutOne }) }).covered).toBe(true);
    // The language is missing altogether: the build could not match all its strings.
    expect(run({ languages: ['en-US'], box: signIn(), words: JSON.stringify({ uk: SIGN_IN_WORDS.uk }) }).covered).toBe(true);
    expect(run({ languages: ['uk-UA'], box: signIn() }).covered).toBe(true);
    expect(run({ languages: ['uk-UA'], box: signIn(), words: '{not json' }).covered).toBe(true);
  });

  it('speaks the titles and the pictures’ words too, and leaves a script’s text alone', () => {
    const box = element(
      'DIV',
      { id: 'prepaint' },
      element('BUTTON', { title: 'Закрыть' }, element('IMG', { alt: 'Логотип' })),
      element('SCRIPT', {}, text('var a="Войти"')),
    );
    const words = JSON.stringify({ uk: { Закрыть: 'Закрити', Логотип: 'Логотип' } });

    expect(run({ languages: ['uk-UA'], box, words })).toMatchObject({ covered: false, page: '[Закрити][Логотип]var a="Войти"' });
  });

  it('does nothing where the build drew no page to cover', () => {
    expect(run({ path: '/uk', languages: ['uk-UA'], words: JSON.stringify({ uk: {} }) })).toMatchObject({ covered: true, page: '' });
  });

  it('reads a word of the list as a word, not as an instruction to the string it replaces', () => {
    const box = element('DIV', { id: 'prepaint' }, element('H1', {}, text('Войти')));

    expect(run({ languages: ['uk-UA'], box, words: JSON.stringify({ uk: { Войти: '$& $1' } }) }).page).toBe('$& $1');
    // A word that happens to be the name of something every object has is not found there.
    expect(run({ languages: ['uk-UA'], box: element('DIV', {}, text('constructor')), words: JSON.stringify({ uk: {} }) })).toMatchObject({
      covered: false,
      page: 'constructor',
    });
  });
});

describe('the language the head script picks', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.resetModules();
  });

  /** What the settings store itself decides for the same browser, read fresh. */
  async function storeLanguage({ stored, languages = ['en-GB'] }: Visit) {
    vi.resetModules();
    vi.stubGlobal('localStorage', { getItem: (key: string) => (key === 'shifter.settings' ? (stored ?? null) : null) });
    vi.stubGlobal('navigator', { languages, language: languages[0] });

    const { useSettings } = await import('../src/lib/settings/store');

    return useSettings.getState().settings.language;
  }

  // The script decides which dictionary to fetch and whether to cover the
  // page; the store decides which one the app then asks for. A difference
  // would fetch one language and wait for the other.
  it.each<Visit>([
    { languages: ['ru-RU'] },
    { languages: ['uk-UA', 'ru-RU'] },
    { languages: ['en-US', 'uk'] },
    { languages: ['de-DE'] },
    { languages: ['ru-RU'], stored: JSON.stringify({ language: 'en' }) },
    { languages: ['en-GB'], stored: JSON.stringify({ language: 'uk' }) },
    { languages: ['uk-UA'], stored: JSON.stringify({ theme: 'dark' }) },
    { languages: ['uk-UA'], stored: 'null' },
    { languages: ['uk-UA'], stored: JSON.stringify({ language: '' }) },
    { languages: ['ru-RU'], stored: JSON.stringify({ language: 'de' }) },
    { languages: ['en-GB'], stored: JSON.stringify({ language: null }) },
    { languages: ['uk-UA'], stored: '{not json' },
  ])('is the one the settings store reads: %o', async (visit) => {
    expect(run(visit).lang).toBe(await storeLanguage(visit));
  });
});
