import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';

import { describe, expect, it } from 'vitest';

import { fontSize } from '../../shared/tokens/tokens';

/*
 * The site had forty-five font sizes in some eight hundred places, written as
 * `text-[0.85rem]` and `text-[0.86rem]` by whoever was at the keyboard, and
 * headings of one rank at 0.95, 0.98 and 1.05rem. They are steps of the
 * shared scale now (`text-sm`, `text-md`…), and this is the ratchet that keeps
 * them so: the count below may go down and may not go up.
 *
 * What is left are the hero figures that sit above the scale's largest step
 * and the headlines and the year's poster figures that size themselves to
 * the viewport with clamp().
 */
const ARBITRARY_ALLOWED = 9;

const SRC = join(import.meta.dirname, '..', 'src');

const sources = (dir: string): string[] =>
  readdirSync(dir).flatMap((name) => {
    const full = join(dir, name);

    if (statSync(full).isDirectory()) return sources(full);

    return /\.(tsx?|css)$/.test(name) ? [full] : [];
  });

const files = sources(SRC).map((file) => [relative(SRC, file), readFileSync(file, 'utf8')] as const);
const text = files.map(([, source]) => source).join('\n');

/*
 * Sizes that are not CSS pixels at all, kept apart from the ratchet above on
 * purpose, by file, so a new one has to be added here and say why.
 *
 * - The charts' labels are SVG text sized in the drawing's own units
 *   (`fontSize="9.5"`). The drawing is scaled to its card's width through its
 *   viewBox, so a label comes out at whatever that width makes of it; no step
 *   of the scale would hold there, and rounding the units to the step
 *   numbers would only make them look as if it did.
 * - An avatar draws its initial as a share of its own size, which is set per
 *   place in pixels.
 *
 * The counts may go down and may not go up.
 */
const UNSCALED: Record<string, number> = {
  'components/charts/charts.tsx': 7,
  'components/charts/glass-charts.tsx': 8,
  'components/ui/avatar.tsx': 2,
};

/** A size in a spelling the list of arbitrary sizes does not read: an SVG attribute or a computed number. */
const unscaled = (source: string) => [
  ...source.matchAll(/\bfontSize=["'{]/g),
  ...source.matchAll(/\bfontSize:\s*(?!['"`])[^,}\s]/g),
];

/**
 * Sizes off the scale, in every spelling: `text-[…]` with a length or a
 * function of one (not a colour), Tailwind's `text-(length:--x)`, and an
 * inline `fontSize: '…'` style.
 */
const arbitrary = [
  ...text.matchAll(/\btext-\[((?:[\d.]+(?:rem|px|em))|(?:clamp|min|max|calc)\([^\]]*\)|length:[^\]]*)\]/g),
  ...text.matchAll(/\btext-\(length:[^)]*\)/g),
  ...text.matchAll(/fontSize:\s*['"`][^'"`]+['"`]/g),
].map((match) => match[0]);

describe('text sizes on the site', () => {
  it('finds the classes to count', () => {
    // A guard on the guard: if this matched nothing, the ratchet below would
    // pass on an empty list and prove nothing.
    const stepped = text.match(/\btext-(micro|2xs|xs|sm|md|base|lg|xl|2xl|3xl|4xl|display)\b/g) ?? [];

    expect(stepped.length).toBeGreaterThan(500);
  });

  it(`have no more than ${ARBITRARY_ALLOWED} sizes off the scale`, () => {
    const unique = [...new Set(arbitrary)].sort();

    expect(unique.length, unique.join('\n')).toBeLessThanOrEqual(ARBITRARY_ALLOWED);
  });

  it('outside the scale’s units are only where the list above says', () => {
    const found: Record<string, number> = Object.fromEntries(
      files
        .map(([file, source]) => [file.split('\\').join('/'), unscaled(source).length] as const)
        .filter(([, count]) => count > 0),
    );

    for (const [file, count] of Object.entries(found)) {
      expect(count, `${file}: sizes outside the scale's units`).toBeLessThanOrEqual(UNSCALED[file] ?? 0);
    }

    // The guard on the guard: the counter still sees the labels it counts.
    expect(found['components/charts/charts.tsx']).toBeGreaterThan(0);
  });

  it('name only steps the scale has', () => {
    // Tailwind's own scale is cleared, so `text-6xl` would build nothing and
    // the text would quietly take its parent's size.
    const steps = new Set(Object.keys(fontSize));
    const named = [...text.matchAll(/(?<![-\w])text-((?:\d)?xs|sm|base|lg|(?:\d)?xl)\b/g)].map((match) => match[1]);

    expect([...new Set(named.filter((step) => !steps.has(step)))]).toEqual([]);
  });
});
