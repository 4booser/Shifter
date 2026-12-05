/*
 * The accent as it ends up on the page, rather than as globals.css spells it.
 *
 * The stylesheet gave dark themes a lighter accent long before anybody saw it:
 * the app wrote the default indigo inline on <html>, which beats every theme
 * block, and every dark theme drew its focus ring at 2.6 to 1. So this reads
 * the themes' tokens, runs the real bindSettingsToDocument against a root that
 * resolves styles the way a browser does (inline first, then the theme), and
 * measures what comes out.
 */
import { readFileSync } from 'node:fs';

import { afterEach, describe, expect, it } from 'vitest';

import { ACCENT_FLOOR, DEFAULT_ACCENT, contrast, fitAccent } from '@/lib/settings/accent';
import { DEFAULT_SETTINGS, THEME_PRESETS, type ThemeMode } from '@/lib/settings/settings';
import { bindSettingsToDocument, useSettings } from '@/lib/settings/store';

const CSS = readFileSync(new URL('../src/app/globals.css', import.meta.url), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');

/** The hex tokens set in the first block whose selector list includes this selector. */
function block(selector: string, from = 0): Record<string, string> {
  const at = CSS.indexOf(selector, from);

  expect(at, `${selector} is in globals.css`).toBeGreaterThan(-1);

  const open = CSS.indexOf('{', at);
  const close = CSS.indexOf('}', open);
  const tokens: Record<string, string> = {};

  for (const line of CSS.slice(open, close).matchAll(/--([a-z0-9-]+):\s*(#[0-9a-fA-F]{6})\s*;/g)) {
    tokens[line[1]] = line[2];
  }

  return tokens;
}

const ROOT = block(':root {');
const DARK_SHARED = block("[data-theme='gradient'] {");
const SYSTEM_DARK = block("[data-theme='system'] {", CSS.indexOf('@media (prefers-color-scheme: dark)'));
const DARK = THEME_PRESETS.filter((theme) => theme.dark).map((theme) => theme.value);

/** Each theme's tokens as a browser resolves them; «system» as it is on a dark OS. */
function themeTokens(theme: ThemeMode): Record<string, string> {
  if (theme === 'system') return { ...ROOT, ...SYSTEM_DARK };

  // The theme's own block is its last: the first «[data-theme='gradient'] {»
  // is the end of the selector list the dark themes share.
  const own = theme === 'light' ? {} : block(`[data-theme='${theme}'] {`, CSS.lastIndexOf(`[data-theme='${theme}'] {`));

  return { ...ROOT, ...(DARK.includes(theme) ? DARK_SHARED : {}), ...own };
}

const DARK_GROUNDS: ThemeMode[] = [...DARK, 'system'];
const LIGHT_GROUNDS: ThemeMode[] = THEME_PRESETS.filter((theme) => !theme.dark && theme.value !== 'system').map((theme) => theme.value);

/** A root element that resolves custom properties the way the cascade does here: inline over the theme's block. */
function fakeRoot() {
  const inline = new Map<string, string>();
  const root = {
    lang: '',
    dataset: {} as Record<string, string>,
    style: {
      setProperty: (name: string, value: string) => void inline.set(name, value),
      removeProperty: (name: string) => void inline.delete(name),
      getPropertyValue: (name: string) => inline.get(name) ?? '',
    },
  };

  const computed = (name: string): string => {
    const theme = root.dataset['theme'] as ThemeMode;

    return inline.get(name) ?? themeTokens(theme)[name.slice(2)] ?? '';
  };

  return { root, inline, computed };
}

const realDocument = globalThis.document;
const realComputed = globalThis.getComputedStyle;

/** Binds the real store to a fake root for one theme and accent, and gives back what the page computes. */
function bound(theme: ThemeMode, accent: string) {
  const { root, inline, computed } = fakeRoot();

  Object.assign(globalThis, {
    document: { documentElement: root },
    getComputedStyle: () => ({
      colorScheme: DARK_GROUNDS.includes(theme) ? 'dark' : 'light',
      getPropertyValue: computed,
    }),
  });

  useSettings.setState({ settings: { ...DEFAULT_SETTINGS, theme, accent } });

  const unbind = bindSettingsToDocument();

  unbind();

  return { inline, computed };
}

afterEach(() => {
  Object.assign(globalThis, { document: realDocument, getComputedStyle: realComputed });
});

describe('the accent the themes carry', () => {
  it('is the default the settings start from', () => {
    expect(DEFAULT_SETTINGS.accent.toUpperCase()).toBe(DEFAULT_ACCENT);
    expect(ROOT['accent'].toUpperCase()).toBe(DEFAULT_ACCENT);
  });

  it.each(DARK_GROUNDS)('holds on %s, against the surface and the page', (theme) => {
    const tokens = themeTokens(theme);

    expect(contrast(tokens['accent'], tokens['surface'])).toBeGreaterThanOrEqual(ACCENT_FLOOR);
    expect(contrast(tokens['accent'], tokens['bg'])).toBeGreaterThanOrEqual(ACCENT_FLOOR);
    // A primary button's label and the «today» figure sit on the accent.
    expect(contrast(tokens['accent-ink'], tokens['accent'])).toBeGreaterThanOrEqual(4.5);
  });
});

describe('the accent after the settings are bound to the page', () => {
  it.each(DARK_GROUNDS)('is the theme’s own on %s when nobody picked one', (theme) => {
    const { inline, computed } = bound(theme, DEFAULT_SETTINGS.accent);

    expect(inline.has('--accent')).toBe(false);
    expect(inline.has('--accent-ink')).toBe(false);

    const accent = computed('--accent');

    expect(contrast(accent, computed('--surface'))).toBeGreaterThanOrEqual(ACCENT_FLOOR);
    expect(contrast(accent, computed('--bg'))).toBeGreaterThanOrEqual(ACCENT_FLOOR);
    expect(contrast(computed('--accent-ink'), accent)).toBeGreaterThanOrEqual(4.5);
  });

  it.each(DARK_GROUNDS.flatMap((theme) => ['#4338CA', '#7C3AED', '#DB2777', '#0F766E', '#1D1D1F'].map((accent) => [theme, accent] as const)))(
    'lightens a picked %s accent %s until it holds',
    (theme, accent) => {
      const { inline, computed } = bound(theme, accent);

      expect(inline.has('--accent')).toBe(true);

      const shown = computed('--accent');

      expect(contrast(shown, computed('--surface'))).toBeGreaterThanOrEqual(ACCENT_FLOOR);
      expect(contrast(shown, computed('--bg'))).toBeGreaterThanOrEqual(ACCENT_FLOOR);
      expect(contrast(computed('--accent-ink'), shown)).toBeGreaterThanOrEqual(4.5);
    },
  );

  it('keeps a picked accent as it is where it already holds', () => {
    const { inline } = bound('dark', '#F59E0B');

    expect(inline.get('--accent')).toBe('#F59E0B');
  });

  it.each(LIGHT_GROUNDS.flatMap((theme) => ['#FBBF24', '#2DD4BF', '#4ADE80', '#38BDF8', '#F472B6', '#818CF8'].map((accent) => [theme, accent] as const)))(
    'darkens a pale picked accent on %s, %s, until it holds',
    (theme, accent) => {
      const { inline, computed } = bound(theme, accent);
      const shown = computed('--accent');

      expect(inline.get('--accent')).not.toBe(accent);
      expect(contrast(shown, computed('--surface'))).toBeGreaterThanOrEqual(ACCENT_FLOOR);
      expect(contrast(shown, computed('--bg'))).toBeGreaterThanOrEqual(ACCENT_FLOOR);
      expect(contrast(computed('--accent-ink'), shown)).toBeGreaterThanOrEqual(4.5);
    },
  );

  it('keeps a picked accent as it is on a light ground', () => {
    const { inline } = bound('light', '#7C3AED');

    expect(inline.get('--accent')).toBe('#7C3AED');
  });

  it('takes the inline accent off again when the default is picked back', () => {
    const { root, inline, computed } = fakeRoot();

    Object.assign(globalThis, {
      document: { documentElement: root },
      getComputedStyle: () => ({ colorScheme: 'dark', getPropertyValue: computed }),
    });

    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, theme: 'dark', accent: '#7C3AED' } });

    const unbind = bindSettingsToDocument();

    expect(inline.has('--accent')).toBe(true);

    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, theme: 'dark', accent: DEFAULT_ACCENT } });

    expect(inline.has('--accent')).toBe(false);

    unbind();
  });
});

describe('fitting an accent', () => {
  it('moves it no further than it has to', () => {
    const fitted = fitAccent('#4F46E5', ['#1f2126', '#17181c']);

    expect(contrast(fitted, '#1f2126')).toBeGreaterThanOrEqual(ACCENT_FLOOR);
    expect(contrast(fitAccent('#4F46E5', ['#1f2126']), '#1f2126')).toBeLessThan(ACCENT_FLOOR + 1);
  });
});
