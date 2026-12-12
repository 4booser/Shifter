/// <reference types="node" />
import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { FontSize } from '@/constants/theme';

/*
 * The app had thirty-two font sizes for one screen width: 12, 12.5, 13 and
 * 13.5 sat side by side, each picked by eye on the day. Every size is a step
 * of the shared scale now, and this keeps it so — a ratchet, not a style
 * guide: the numbers below may only go down.
 */

const SRC = path.resolve(import.meta.dirname, '..', 'src');

const sources = (dir: string): string[] =>
  readdirSync(dir).flatMap((name) => {
    const full = path.join(dir, name);

    if (statSync(full).isDirectory()) return sources(full);

    return /\.tsx?$/.test(name) ? [full] : [];
  });

const files = sources(SRC).map((file) => ({ file: path.relative(SRC, file), text: readFileSync(file, 'utf8') }));

/** Sizes written as a number rather than as a step. */
const LITERALS_ALLOWED = 0;

/** NativeWind's arbitrary sizes, `text-[15px]`, the same thing in a class. */
const ARBITRARY_ALLOWED = 0;

/*
 * The steps below the eleven-point floor, and where each may be used. A tab
 * label, a figure in a calendar or money-grid cell, a month on the year's
 * heat strip, the tag over a chart's bar pair, the time in a rota chip, the
 * caps label under a figure in a three-across row: places with a hard width
 * on a 320-point phone and a glance's worth of reading. Anywhere else, eleven.
 */
const MICRO_ALLOWED = [
  'app/board.tsx',
  'app/day/[date].tsx',
  'app/live.tsx',
  'components/bank-analysis.tsx',
  'components/bank-charts.tsx',
  'components/money-grid.tsx',
  'components/month-grid.tsx',
  'components/tab-bar.tsx',
  'components/year-heat.tsx',
];

describe('font sizes', () => {
  it('finds the screens to read', () => {
    expect(files.length).toBeGreaterThan(50);
    expect(files.filter(({ text }) => text.includes('fontSize')).length).toBeGreaterThan(40);
  });

  it('come from the scale, not from a number', () => {
    // Anything but a step: a number, a sum, a ternary of two numbers.
    const literals = files.flatMap(({ file, text }) =>
      [...text.matchAll(/fontSize\s*[:=]\s*\{?\s*(?![\s{]|FontSize[.[])([^,}\n]+)/g)].map((match) => `${file}: ${match[1].trim()}`),
    );

    expect(literals.length, literals.join('\n')).toBeLessThanOrEqual(LITERALS_ALLOWED);
  });

  it('come from the scale in a class as well', () => {
    const arbitrary = files.flatMap(({ file, text }) =>
      [...text.matchAll(/\btext-\[[0-9.]+(?:px|rem|pt)?\]/g)].map((match) => `${file}: ${match[0]}`),
    );

    expect(arbitrary.length, arbitrary.join('\n')).toBeLessThanOrEqual(ARBITRARY_ALLOWED);
  });

  it('name only steps the scale has', () => {
    const steps = new Set(Object.keys(FontSize));
    const unknown = files.flatMap(({ file, text }) =>
      [...text.matchAll(/FontSize(?:\.([A-Za-z0-9_]+)|\['([^']+)'\])/g)]
        .map((match) => match[1] ?? match[2])
        .filter((step) => !steps.has(step))
        .map((step) => `${file}: ${step}`),
    );

    expect(unknown).toEqual([]);
  });

  it('are twelve at the most', () => {
    expect(new Set(Object.values(FontSize)).size).toBeLessThanOrEqual(12);
  });

  it('go below eleven points only where there is no room for eleven', () => {
    expect(FontSize['2xs']).toBe(11);

    const small = Object.entries(FontSize)
      .filter(([, size]) => size < 11)
      .map(([step]) => step);
    // As a StyleSheet step or as NativeWind's class of the same name.
    const users = files
      .filter(({ text }) =>
        small.some((step) => new RegExp(`FontSize(?:\\.${step}\\b|\\['${step}'\\])|\\btext-${step}\\b`).test(text)),
      )
      .map(({ file }) => file);

    expect(users.filter((file) => !MICRO_ALLOWED.includes(file))).toEqual([]);
  });
});
