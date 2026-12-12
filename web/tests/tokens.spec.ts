import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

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

describe('the colour classes the site names', () => {
  /*
   * A colour utility the theme does not define builds no CSS and fails
   * nowhere: `text-muted-foreground`, a name from another kit, left the 404
   * in the ordinary text colour. Every `text-…` class is a step of the scale,
   * a colour of the theme, Tailwind's white, or one of its non-colour text
   * utilities.
   */
  const SRC = join(import.meta.dirname, '..', 'src');
  const sources = (dir: string): string[] =>
    readdirSync(dir).flatMap((name) => {
      const full = join(dir, name);

      if (statSync(full).isDirectory()) return sources(full);

      return /\.tsx?$/.test(name) ? [full] : [];
    });

  const themed = new Set([...CSS.matchAll(/--color-([a-z0-9-]+):/g)].map((m) => m[1]));
  const steps = new Set(Object.keys(fontSize));
  const tailwind = new Set(['white', 'left', 'center', 'right', 'justify', 'start', 'end', 'wrap', 'nowrap', 'balance', 'pretty', 'ellipsis', 'clip']);

  // Followed by a colon it is a property in a style string, not a class.
  const named = sources(SRC).flatMap((file) =>
    [...readFileSync(file, 'utf8').matchAll(/(?<![-\w])text-([a-z0-9][a-z0-9-]*)(?:\/\d+)?(?![-\w]|\s*:)/g)].map((m) => m[1]),
  );

  it('finds the classes to check', () => {
    expect(themed.has('muted')).toBe(true);
    expect(named.length).toBeGreaterThan(500);
  });

  it('are all ones the stylesheet builds', () => {
    const unknown = [...new Set(named)].filter((name) => !themed.has(name) && !steps.has(name) && !tailwind.has(name));

    expect(unknown).toEqual([]);
  });
});

describe('the pages the server writes', () => {
  /*
   * A roster link, a gig card and the page a letter's way out lands on are
   * written by the server and load no bundle, so the shell copies the palette
   * into two :root blocks of its own. Those are held to shared/tokens like the
   * web's, and nothing else on those pages may spell a colour.
   */
  const api = join(import.meta.dirname, '..', '..', 'server', 'src', 'Api');
  const shell = readFileSync(join(api, 'Pages', 'PublicPage.cs'), 'utf8');
  const roster = readFileSync(join(api, 'Pages', 'RosterPage.cs'), 'utf8');
  // The way out of the month's letter is one of them too.
  const letters = readFileSync(join(api, 'Controllers', 'LettersController.cs'), 'utf8');

  const roots = [...shell.matchAll(/:root\{([^}]*)\}/g)].map((m) =>
    Object.fromEntries([...m[1].matchAll(/--([a-z0-9-]+):([^;]+)(?:;|$)/g)].map((d) => [d[1], d[2].trim()])),
  );

  /** The shell's block, against the same properties of the shared palette. */
  const expectShared = (css: Record<string, string>, tokens: BasePalette) => {
    const byProperty = Object.fromEntries(Object.entries(PROPERTY).map(([token, property]) => [property, token as keyof BasePalette]));

    expect(Object.keys(css).length).toBeGreaterThan(5);

    for (const [property, colour] of Object.entries(css)) {
      expect(byProperty[property], `--${property} is not a colour of the shared palette`).toBeDefined();
      expect(rgba(colour), `--${property}`).toEqual(rgba(tokens[byProperty[property]]));
    }
  };

  it('has a light block and a dark one', () => {
    expect(roots).toHaveLength(2);
    // The second one is the dark one only if it sits inside the query.
    expect(shell).toMatch(/@media \(prefers-color-scheme:dark\)\{\s*:root\{/);
  });

  it('is shared/tokens in the light block', () => {
    expectShared(roots[0], palette.light);
  });

  it('is shared/tokens in the dark block', () => {
    expect(Object.keys(roots[1]).sort()).toEqual(Object.keys(roots[0]).sort());
    expectShared(roots[1], palette.dark);
  });

  it('names no colour outside those blocks', () => {
    // Only the doc comments go, so a line holding a link is still read whole.
    const rest = (shell.replace(/:root\{[^}]*\}/g, '') + roster + letters).replace(/^\s*\/\/\/.*$/gm, '');

    expect(rest.match(/(?<!&)#[0-9a-f]{3,8}\b|\b(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch|color)\(/gi) ?? []).toEqual([]);
  });

  it('uses only the variables it sets', () => {
    const set = new Set(Object.keys(roots[0]));
    const used = [...(shell + roster + letters).matchAll(/var\(--([a-z0-9-]+)\)/g)].map((m) => m[1]);

    expect(used.length).toBeGreaterThan(10);
    expect([...new Set(used)].filter((name) => !set.has(name))).toEqual([]);
  });

  it('is the shell the letters page is written into', () => {
    // A page of its own once had its own paper, its own grey and no dark.
    expect(letters).toMatch(/PublicPage\.Render\(/);
    expect(letters).not.toMatch(/<html|<style|style=/i);
  });
});

describe('what the server draws on paper', () => {
  /*
   * The month's letter and the income statement are drawn by the server in
   * light colours only: a mail client paints its own ground, and a PDF is a
   * page. Their colours are one C# copy of the light palette, held here to
   * shared/tokens, and neither of the two may spell a colour of its own.
   */
  const application = join(import.meta.dirname, '..', '..', 'server', 'src', 'Application');
  const paper = readFileSync(join(application, 'Common', 'Look', 'Paper.cs'), 'utf8');
  const drawers = ['Features/Mail/MonthlyLetter.cs', 'Features/Papers/PapersService.cs'].map((file) => ({
    file,
    source: readFileSync(join(application, ...file.split('/')), 'utf8'),
  }));

  const colours = Object.fromEntries(
    [...paper.matchAll(/public const string (\w+) = "([^"]+)";/g)].map((m) => [m[1][0].toLowerCase() + m[1].slice(1), m[2]]),
  );

  it('is the light palette of shared/tokens', () => {
    expect(Object.keys(colours).length).toBeGreaterThanOrEqual(5);
    // Every colour in the file is one of the constants read above, so one
    // written another way cannot slip past the comparison.
    expect(paper.match(/#[0-9a-f]{3,8}\b/gi)).toHaveLength(Object.keys(colours).length);

    for (const [token, colour] of Object.entries(colours)) {
      expect(token in palette.light, `${token} is not a colour of the shared palette`).toBe(true);
      expect(rgba(colour), token).toEqual(rgba(palette.light[token as keyof BasePalette]));
    }
  });

  it.each(drawers.map(({ file }) => file))('is all %s draws in', (file) => {
    const source = drawers.find((drawer) => drawer.file === file)!.source.replace(/^\s*\/\/\/.*$/gm, '');

    expect(source).toMatch(/Paper\.[A-Z]/);
    expect(
      source.match(/(?<!&)#[0-9a-f]{3,8}\b|\b(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch|color)\(|\bColors?\.[A-Z]/gi) ?? [],
    ).toEqual([]);
    // An inline style names its colour by word as easily as by number:
    // every colour a style sets is one of Paper's.
    expect(source.match(/\b(?:color|background(?:-color)?|border(?:-[a-z]+)?-color)\s*:\s*(?!\{Paper\.|" \+ Paper\.)[^;"]*/gi) ?? []).toEqual([]);
  });
});
