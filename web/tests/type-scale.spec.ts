import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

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

const text = sources(SRC).map((file) => readFileSync(file, 'utf8')).join('\n');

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

  it('name only steps the scale has', () => {
    // Tailwind's own scale is cleared, so `text-6xl` would build nothing and
    // the text would quietly take its parent's size.
    const steps = new Set(Object.keys(fontSize));
    const named = [...text.matchAll(/(?<![-\w])text-((?:\d)?xs|sm|base|lg|(?:\d)?xl)\b/g)].map((match) => match[1]);

    expect([...new Set(named.filter((step) => !steps.has(step)))]).toEqual([]);
  });
});
