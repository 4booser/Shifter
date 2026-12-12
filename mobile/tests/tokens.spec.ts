/// <reference types="node" />
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { Colors } from '@/constants/theme';
import { fontSize, palette } from '@/lib/tokens';

/*
 * The app's palette used to be a copy of the web's, typed in by hand, and it
 * had drifted from the first commit: another paper, another ink, another red.
 * It is read from shared/tokens now. What cannot import it — the stylesheet
 * NativeWind reads, its Tailwind config, the splash in app.json and the
 * widget's Swift fallbacks — is held to it here.
 */

const root = path.resolve(import.meta.dirname, '..');
const read = (file: string) => readFileSync(path.join(root, file), 'utf8');

const sources = (dir: string): string[] =>
  readdirSync(dir).flatMap((name) => {
    const full = path.join(dir, name);

    if (statSync(full).isDirectory()) return sources(full);

    return /\.tsx?$/.test(name) ? [full] : [];
  });

/** `--name: value;` pairs of the first block after `at`. */
const block = (css: string, at: RegExp): Record<string, string> => {
  const start = css.search(at);

  expect(start, `no ${at} in global.css`).toBeGreaterThanOrEqual(0);

  const open = css.indexOf('{', css.indexOf(':root', start));
  const body = css.slice(open + 1, css.indexOf('}', open));

  return Object.fromEntries([...body.matchAll(/--([a-z-]+):\s*([^;]+);/g)].map((m) => [m[1], m[2].trim()]));
};

describe('the palette', () => {
  it.each(['light', 'dark'] as const)('is shared/tokens in the %s scheme', (scheme) => {
    const tokens = palette[scheme];

    expect(Colors[scheme]).toEqual({
      text: tokens.text,
      textSecondary: tokens.muted,
      background: tokens.bg,
      backgroundElement: tokens.surface,
      backgroundSelected: tokens.surface2,
      border: tokens.border,
      accent: tokens.accent,
      accentInk: tokens.accentInk,
      accentSoft: tokens.accentSoft,
      good: tokens.good,
      danger: tokens.danger,
    });
  });

  it.each([
    ['light', /^:root/m],
    ['dark', /prefers-color-scheme: dark/],
  ] as const)('is what global.css gives NativeWind in the %s scheme', (scheme, at) => {
    const colours = Colors[scheme];

    expect(block(read('global.css'), at)).toEqual({
      ink: colours.text,
      muted: colours.textSecondary,
      canvas: colours.background,
      element: colours.backgroundElement,
      chosen: colours.backgroundSelected,
      line: colours.border,
      accent: colours.accent,
      'accent-ink': colours.accentInk,
      'accent-soft': colours.accentSoft,
      good: colours.good,
      danger: colours.danger,
    });
  });

  it('paints the splash with the same ground', () => {
    const splash = JSON.parse(read('app.json')).expo.plugins.find(
      (plugin: unknown) => Array.isArray(plugin) && plugin[0] === 'expo-splash-screen',
    )[1];

    expect(splash.backgroundColor.toLowerCase()).toBe(palette.light.bg);
    expect(splash.dark.backgroundColor.toLowerCase()).toBe(palette.dark.bg);
  });

  it('gives the widget the same fallbacks', () => {
    const swift = read('targets/widget/Palette.swift');
    const fallback = (asset: string) => {
      const match = new RegExp(`named\\("\\$${asset}", light: 0x([0-9A-F]{6}), dark: 0x([0-9A-F]{6})\\)`).exec(swift);

      expect(match, `no fallback for ${asset}`).not.toBeNull();

      return { light: `#${match![1].toLowerCase()}`, dark: `#${match![2].toLowerCase()}` };
    };

    expect(fallback('accent')).toEqual({ light: palette.light.accent, dark: palette.dark.accent });
    expect(fallback('widgetBackground')).toEqual({ light: palette.light.surface, dark: palette.dark.surface });
  });
});

const channel = (value: number): number =>
  value <= 0.03928 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;

const luminance = (hex: string): number => {
  const [r, g, b] = [1, 3, 5].map((at) => parseInt(hex.slice(at, at + 2), 16) / 255);

  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
};

const contrast = (one: string, two: string): number => {
  const [light, dark] = [luminance(one), luminance(two)].sort((a, b) => b - a);

  return (light + 0.05) / (dark + 0.05);
};

/*
 * The dark accent and red are the web's, lighter than the phone's old ones,
 * and white on them reads under 3 to 1: 2.9 on the accent, 2.7 on the red.
 * The web draws near-black on them (--accent-ink); so does the phone now,
 * on every solid fill the palette has.
 */
describe('text on a solid fill', () => {
  it.each(['light', 'dark'] as const)('reads at 3 to 1 or better in the %s scheme', (scheme) => {
    const colours = Colors[scheme];
    const fills = { accent: colours.accent, danger: colours.danger, good: colours.good, muted: colours.textSecondary };
    const poor = Object.entries(fills)
      .map(([fill, colour]) => [fill, contrast(colours.accentInk, colour)] as const)
      .filter(([, ratio]) => ratio < 3);

    expect(poor).toEqual([]);
  });

  it('is the ink, not white, wherever the fill is the palette’s', () => {
    // White stays only on colours a person picked (a paint, a place), which
    // the palette does not know, and on the story picture, which is always dark.
    const white = sources(path.join(root, 'src'))
      .flatMap((file) =>
        readFileSync(file, 'utf8')
          .split('\n')
          .filter((line) => /color: '#fff(fff)?'|color="#fff"|text-white/i.test(line))
          .map((line) => `${path.relative(root, file)}: ${line.trim()}`),
      )
      .filter((line) => !line.startsWith('src/components/week-story.tsx'));

    expect(white).toEqual([
      "src/app/(tabs)/index.tsx: barChipMark: { fontSize: FontSize.xl, color: '#fff' },",
      'src/app/places.tsx: <Ionicons name="checkmark" size={15} color="#fff" />',
      "src/components/month-grid.tsx: tickMark: { color: '#fff', fontSize: FontSize.micro, fontWeight: '900', lineHeight: 12 },",
    ]);
  });
});

describe('the type scale NativeWind reads', () => {
  it('is shared/tokens, step for step', () => {
    // A config file of plain CommonJS, with a preset that needs no device.
    const config = createRequire(import.meta.url)(path.join(root, 'tailwind.config.js')) as { theme: { fontSize: Record<string, string> } };

    expect(config.theme.fontSize).toEqual(
      Object.fromEntries(Object.entries(fontSize).map(([step, px]) => [step, `${px}px`])),
    );
  });
});
