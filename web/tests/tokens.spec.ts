import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';

import { fontSize, palette, ROOT_PX, type BasePalette } from '../../shared/tokens/tokens';

/*
 * The stylesheet is where the web draws its colours from, and the contrast
 * spec checks them there; shared/tokens is where the phone reads the same
 * colours from. This holds the two to each other: a colour changed on one
 * side only fails here instead of making the two clients two products again.
 * The named themes (sand, ocean, plum…) are a layer over these blocks and are
 * not shared.
 */

const CSS = readFileSync(new URL('../src/app/globals.css', import.meta.url), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');

/** The custom properties set by the block that opens right after `selector`. */
const block = (selector: string): Record<string, string> => {
  const at = CSS.indexOf(`${selector} {`);

  expect(at, `no ${selector} block in globals.css`).toBeGreaterThanOrEqual(0);

  const open = CSS.indexOf('{', at);
  const body = CSS.slice(open + 1, CSS.indexOf('}', open));

  return Object.fromEntries([...body.matchAll(/--([a-z0-9-]+):\s*([^;]+);/g)].map((m) => [m[1], m[2].trim()]));
};

/** A colour as four numbers, whichever of the two spellings it came in. */
const rgba = (colour: string): number[] => {
  const hex = /^#([0-9a-f]{6})$/i.exec(colour);

  if (hex) return [0, 2, 4].map((at) => parseInt(hex[1].slice(at, at + 2), 16)).concat(1);

  const css = /^rgba?\((\d+)[ ,]+(\d+)[ ,]+(\d+)\s*[/,]\s*([\d.]+)(%?)\)$/.exec(colour.trim());

  if (css === null) throw new Error(`cannot read ${colour}`);

  const alpha = Number(css[4]) / (css[5] === '%' ? 100 : 1);

  return [Number(css[1]), Number(css[2]), Number(css[3]), alpha];
};

const PROPERTY: Record<keyof BasePalette, string> = {
  bg: 'bg',
  surface: 'surface',
  surface2: 'surface-2',
  border: 'border',
  borderStrong: 'border-strong',
  text: 'text',
  muted: 'muted',
  faint: 'faint',
  accent: 'accent',
  accentInk: 'accent-ink',
  accentSoft: 'accent-soft',
  good: 'good',
  danger: 'danger',
  warn: 'warn',
};

const expectSame = (css: Record<string, string>, tokens: BasePalette) => {
  const read = Object.fromEntries(
    Object.entries(PROPERTY).map(([token, property]) => [token, css[property] && rgba(css[property])]),
  );
  const shared = Object.fromEntries(Object.entries(tokens).map(([token, colour]) => [token, rgba(colour)]));

  expect(read).toEqual(shared);
};

describe('the base palette in globals.css', () => {
  it('is shared/tokens in the light theme, the bare :root', () => {
    expectSame(block(':root'), palette.light);
  });

  it('is shared/tokens in the dark theme', () => {
    // The dark accents and states are set once for every dark theme; the
    // grounds are the dark theme's own.
    expectSame({ ...block("[data-theme='gradient']"), ...block("[data-theme='dark']") }, palette.dark);
  });

  it('is shared/tokens again when the system asks for dark', () => {
    expectSame(block("[data-theme='system']"), palette.dark);
  });
});

describe('the type scale in globals.css', () => {
  const steps = Object.fromEntries(
    [...CSS.matchAll(/--text-([a-z0-9]+):\s*calc\(([\d.]+)rem \/ (\d+)\);/g)].map((m) => [m[1], [Number(m[2]), Number(m[3])]]),
  );

  it('clears Tailwind’s own before it sets its steps', () => {
    expect(CSS).toMatch(/@theme static \{\s*--text-\*: initial;/);
  });

  it('is shared/tokens, step for step, in rem over the 15px root', () => {
    expect(block(':root')['font-size']).toBe(`${ROOT_PX}px`);
    expect(steps).toEqual(Object.fromEntries(Object.entries(fontSize).map(([step, px]) => [step, [px, ROOT_PX]])));
  });

  it('is what the stylesheet’s own classes set their text in', () => {
    const sizes = [...CSS.matchAll(/(?<![-\w])font-size:\s*([^;]+);/g)].map((m) => m[1].trim());
    const off = sizes.filter(
      (size) => !/^var\(--text-[a-z0-9]+\)$/.test(size) && size !== 'var(--font-size)' && size !== 'var(--tile-value-size, var(--text-2xl))',
    );

    expect(sizes.length).toBeGreaterThan(10);
    expect(off).toEqual([]);
  });
});
