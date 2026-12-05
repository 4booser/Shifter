/* A row of options says which one is on: the shared Segmented, and a guard against rows drawn by hand without it. */
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';

import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';

import { Segmented } from '@/components/ui/bits';

const SRC = join(import.meta.dirname, '..', 'src');

const filesUnder = (directory: string): string[] =>
  readdirSync(directory).flatMap((entry) => {
    const full = join(directory, entry);

    return statSync(full).isDirectory() ? filesUnder(full) : full.endsWith('.tsx') ? [full] : [];
  });

/** The opening tag that starts at this index, read up to its own «>» — not one inside an arrow or an expression. */
function tagAt(source: string, start: number): string {
  let depth = 0;

  for (let at = start; at < source.length; at++) {
    const char = source[at];

    if (char === '{') depth++;
    else if (char === '}') depth--;
    else if (char === '>' && depth === 0) return source.slice(start, at + 1);
  }

  return source.slice(start);
}

/** Every element drawn with the seg-btn class by hand, as file and tag. */
function handDrawnOptions(): { file: string; tag: string }[] {
  const found: { file: string; tag: string }[] = [];

  for (const file of filesUnder(SRC)) {
    const name = relative(SRC, file);

    // The one place an option row is drawn, which every other goes through.
    if (name === join('components', 'ui', 'bits.tsx')) continue;

    const source = readFileSync(file, 'utf8');

    // The class itself, not a selector reaching into a Segmented: «[&_.seg-btn]:flex-1».
    for (const match of source.matchAll(/className=\{?[`'"][^`'"]*(?<![.\w-])seg-btn\b/g)) {
      const start = source.lastIndexOf('<', match.index);

      found.push({ file: name, tag: tagAt(source, start) });
    }
  }

  return found;
}

describe('rows of options', () => {
  it('finds the rows it is guarding', () => {
    // A guard on the guard: a pattern that matched nothing would pass below.
    expect(handDrawnOptions().length).toBeGreaterThan(0);
  });

  it('are drawn through Segmented, or say which option is on themselves', () => {
    const silent = handDrawnOptions()
      .filter(({ tag }) => !/\baria-pressed=/.test(tag))
      // The bank's month arrows and the month between them are not options
      // anybody picks between: there is nothing for them to say is pressed.
      .filter(({ file, tag }) => !(file === join('app', 'bank', 'page.tsx') && /aria-label=|<span/.test(tag)))
      .map(({ file, tag }) => `${file}: ${tag.split('\n')[0].trim()}`);

    expect(silent).toEqual([]);
  });
});

describe('Segmented', () => {
  const render = (value: string, extra: Record<string, unknown> = {}) =>
    renderToStaticMarkup(
      createElement(Segmented<string>, {
        value,
        options: [
          { value: 'month', label: 'This month' },
          { value: 'last', label: 'Last month' },
          { value: 'all', label: 'All time' },
        ],
        onChange: () => {},
        ...extra,
      }),
    );

  it('marks only the chosen option pressed', () => {
    const pressed = [...render('last').matchAll(/aria-pressed="(true|false)"[^>]*>([^<]+)</g)].map(
      (match) => [match[2], match[1]],
    );

    expect(pressed).toEqual([
      ['This month', 'false'],
      ['Last month', 'true'],
      ['All time', 'false'],
    ]);
  });

  it('is one group, named when it is given a name', () => {
    expect(render('month', { label: 'Period' })).toMatch(/^<div class="seg [^"]*" role="group" aria-label="Period">/);
    expect(render('month')).not.toContain('aria-label');
  });

  it('takes a class for the row and for each option', () => {
    const html = render('month', { className: 'flex-wrap', buttonClassName: 'justify-center' });

    expect(html).toMatch(/^<div class="seg flex-wrap"/);
    expect(html.match(/justify-center/g)).toHaveLength(3);
  });
});
