import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';

/** Every theme, checked against the surface it is painted on. */

const CSS = readFileSync(new URL('../src/app/globals.css', import.meta.url), 'utf8');

const channel = (value: number): number =>
  value <= 0.03928 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;

const luminance = (hex: string): number => {
  const [r, g, b] = [1, 3, 5].map((at) => parseInt(hex.slice(at, at + 2), 16) / 255);

  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
};

/** The WCAG ratio, 1 (identical) to 21 (black on white). */
const contrast = (one: string, two: string): number => {
  const [light, dark] = [luminance(one), luminance(two)].sort((a, b) => b - a);

  return (light + 0.05) / (dark + 0.05);
};

/** Every block in the stylesheet, as a map of the tokens it sets. */
function themes(): Map<string, Record<string, string>> {
  const found = new Map<string, Record<string, string>>();
  const base: Record<string, string> = {};
  let printed: Record<string, string> | undefined;

  // Comments first: a stylesheet header full of prose about braces makes any
  // single sweeping regex read the file wrong, quietly and in its favour.
  const css = CSS.replace(/\/\*[\s\S]*?\*\//g, '');
  const print = css.indexOf('@media print');

  // Each selector, then the balanced block after it. Simpler than one pattern
  // over the whole file and it cannot swallow the block it was aiming at.
  for (const at of css.matchAll(/(^|[};])\s*((?::root|\[data-theme=)[^{]*)\{/gm)) {
    const selector = at[2].trim();
    const open = at.index! + at[0].length;
    const close = css.indexOf('}', open);

    if (close === -1) continue;

    const tokens: Record<string, string> = {};

    for (const line of css.slice(open, close).matchAll(/--([a-z0-9-]+):\s*(#[0-9a-fA-F]{6})\s*;/g)) {
      tokens[line[1]] = line[2];
    }

    if (Object.keys(tokens).length === 0) continue;

    if (selector.startsWith(':root')) {
      // The paper a page prints on is its own palette and must not be read
      // as the light theme's, which every other theme is laid over.
      const inPrint = print >= 0 && at.index! > print && css.lastIndexOf('@media', at.index!) === print;

      if (inPrint) printed = { ...base, ...(printed ?? {}), ...tokens };
      else Object.assign(base, tokens);

      continue;
    }

    // "[data-theme='dark'], [data-theme='night'], …" sets the same tokens for
    // several themes at once.
    for (const name of selector.split(',')) {
      const match = /\[data-theme='([a-z]+)'\]/.exec(name.trim());

      if (match === null) continue;

      found.set(match[1], { ...base, ...(found.get(match[1]) ?? {}), ...tokens });
    }
  }

  // Light is the bare :root, which no [data-theme] block names.
  found.set('paper', { ...base });

  if (printed !== undefined) found.set('print', printed);

  return found;
}

/** Three to one. */
const FLOOR = 3;

const CARRIERS = ['danger', 'good', 'warn', 'accent'];

/** What text is painted on: the page, a card, and a well inside a card. */
const GROUNDS = ['bg', 'surface', 'surface-2'];

describe('every theme against the surface it is painted on', () => {
  const all = themes();

  it('finds all the themes the stylesheet defines', () => {
    // A guard on the guard: a regex that quietly matched nothing would pass
    // every check below and prove nothing at all.
    expect(all.size).toBeGreaterThanOrEqual(8);
    expect([...all.keys()]).toContain('plum');
  });

  for (const [name, tokens] of all) {
    it(`reads on ${name}`, () => {
      const surface = tokens['surface'];

      expect(surface, `${name} has no surface`).toBeDefined();

      const failures = CARRIERS.filter((token) => {
        const colour = tokens[token];

        return colour !== undefined && contrast(colour, surface) < FLOOR;
      }).map((token) => `${token} ${tokens[token]} on ${surface}: ${contrast(tokens[token], surface).toFixed(2)}`);

      expect(failures).toEqual([]);
    });

    it(`keeps ${name} text legible`, () => {
      // Body text is held to the full 4.5, which is the one place the large
      // text allowance does not apply.
      expect(contrast(tokens['text'], tokens['surface'])).toBeGreaterThanOrEqual(4.5);
      // Muted is still text somebody has to read, not decoration.
      expect(contrast(tokens['muted'], tokens['surface'])).toBeGreaterThanOrEqual(FLOOR);
    });

    it(`keeps faint the quietest text on ${name}, and still text`, () => {
      const grounds = GROUNDS.map((ground) => tokens[ground]).filter((colour) => colour !== undefined);

      expect(grounds.length).toBe(GROUNDS.length);

      // Quieter than muted on every ground, or the two names say the wrong
      // thing about which line matters less.
      for (const ground of grounds) {
        expect(contrast(tokens['faint'], ground), `faint against muted on ${ground}`).toBeLessThan(
          contrast(tokens['muted'], ground),
        );
        expect(contrast(tokens['faint'], ground), `faint on ${ground}`).toBeGreaterThanOrEqual(FLOOR);
      }
    });
  }

  it('reads faint at the full 4.5 on every light ground', () => {
    // Faint is set small: a hint, a footnote, an axis label. On the light
    // themes it was raised to read at 4.5 on the darkest ground it sits on,
    // an inset panel, and making it lighter than muted must not undo that.
    const light = [...all].filter(([, tokens]) => luminance(tokens['surface']) > 0.5);

    expect(light.map(([name]) => name)).toEqual(expect.arrayContaining(['paper', 'sand', 'print']));

    const failures = light.flatMap(([name, tokens]) =>
      GROUNDS.filter((ground) => contrast(tokens['faint'], tokens[ground]) < 4.5).map(
        (ground) => `${name}: faint ${tokens['faint']} on ${ground} ${tokens[ground]}: ${contrast(tokens['faint'], tokens[ground]).toFixed(2)}`,
      ),
    );

    expect(failures).toEqual([]);
  });
});
