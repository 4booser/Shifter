import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { afterEach, describe, expect, it, vi } from 'vitest';

import { LANDING_PATHS } from '../src/components/landing/paths';
import { DICTIONARY_META, headScript } from '../src/components/layout/head-script';
import { PRERENDER_LANGUAGE } from '../src/lib/settings/settings';

const CHUNKS = { ru: 'static/chunks/ru-words.js', uk: 'static/chunks/uk-words.js' };
const PRELOADS = { ru: '/_next/static/chunks/ru-words.js', uk: '/_next/static/chunks/uk-words.js' };

interface Visit {
  path?: string;
  /** What localStorage holds under shifter.settings, as written. */
  stored?: string;
  languages?: string[];
  /** Whether the build wrote the dictionaries' addresses into the page. */
  stamped?: boolean;
}

/** Runs the head script against a pretend browser and says what it did to the document. */
function run({ path = '/login', stored, languages = ['en-GB'], stamped = true }: Visit) {
  const attributes: Record<string, string> = {};
  const appended: { rel: string; as: string; href: string }[] = [];
  const root = {
    lang: 'ru',
    dataset: {} as Record<string, string>,
    style: { setProperty: () => undefined },
    setAttribute: (name: string, value: string) => {
      attributes[name] = value;
    },
  };

  const document = {
    documentElement: root,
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

  return { lang: root.lang, covered: attributes['data-prepaint'] === 'covered', preloads: appended.map((link) => link.href) };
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
