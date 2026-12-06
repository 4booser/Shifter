import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';

import { GIG_CATEGORIES } from '@/lib/api/gigs';
import { RELEASES } from '@/components/whats-new/releases';
import WhatsNewPage from '@/app/whats-new/page';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';
import LANDING_RU from '../src/components/landing/words.ru';
import LANDING_UK from '../src/components/landing/words.uk';

/**
 * The pages a stranger reads before signing up — the landing, the roadmap and
 * «What’s new» — said things the product did not: a count of roles nobody
 * kept up, a lock screen and a widget the web does not have, a changelog
 * behind the sign-in form, and nothing at all about the schedule by link.
 */
const read = (path: string) => readFileSync(join(__dirname, '..', path), 'utf8');

describe('the count of roles', () => {
  /** Every «36 ролей» written down anywhere a person reads it. */
  const written = [
    'src/app/roadmap/page.tsx',
    'src/components/dashboard/tips-ticker.tsx',
    'src/components/landing/words.ru.ts',
    'src/components/landing/words.uk.ts',
    'src/lib/i18n/dictionaries.ru.ts',
    'src/lib/i18n/dictionaries.uk.ts',
  ].flatMap((path) =>
    [...read(path).matchAll(/(\d+)\s+(?:ролей|ролі|професій|roles|trades)(?!\p{L})/gu)].map((m) => `${path}: ${m[1]}`),
  );

  it('is the catalogue’s own wherever it is written as a number', () => {
    // Russian and Ukrainian sentences are read as well as English ones.
    expect(written.filter((entry) => entry.includes('words.ru') || entry.includes('dictionaries.uk')).length).toBeGreaterThan(0);
    expect(written.filter((entry) => !entry.endsWith(`: ${GIG_CATEGORIES.length}`))).toEqual([]);
  });

  it('is counted from the catalogue on the landing and the roadmap, not typed in', () => {
    const landing = read('src/components/landing/landing.tsx');

    expect(landing).toMatch(/value: String\(GIG_CATEGORIES\.length\)/);
    expect(landing).toMatch(/\.replace\('\{count\}', String\(GIG_CATEGORIES\.length\)\)/);
    expect(read('src/app/roadmap/page.tsx')).toMatch(/\$\{GIG_CATEGORIES\.length\} ролей/);
  });

  it('bends «ролей» the way the number asks', () => {
    // The phrases say «ролей» around the number; a catalogue of 31 or 34
    // would need another word, and this is where that would be noticed.
    expect(new Intl.PluralRules('ru').select(GIG_CATEGORIES.length)).toBe('many');
    expect(new Intl.PluralRules('uk').select(GIG_CATEGORIES.length)).toBe('many');
  });
});

describe('the landing’s promises', () => {
  const landing = read('src/components/landing/landing.tsx');
  /** The block «While you are in the weeds, it counts», up to the next one. */
  const shift = landing.slice(landing.indexOf('id="shift"'), landing.indexOf('</section>', landing.indexOf('id="shift"')));
  // Multi-line calls too: the block's intro is one.
  const said = [...shift.matchAll(/say\(\s*(['"])((?:(?!\1)[^\\]|\\.)*)\1,?\s*\)/g)].map((m) => m[2].replace(/\\'/g, "'"));

  it('promises in its main block only what the web does, in either language', () => {
    expect(said.length).toBeGreaterThan(5);

    // The app is not in the stores: the lock screen and the widget live in
    // its own section, beside «Coming to».
    const app = /lock screen|widget|локскрин|віджет|виджет/i;

    for (const phrase of said) {
      expect(phrase, phrase).not.toMatch(app);
      expect(LANDING_RU[phrase] ?? '', phrase).not.toMatch(app);
      expect(LANDING_UK[phrase] ?? '', phrase).not.toMatch(app);
    }
  });

  it('marks dictation as coming in the app', () => {
    const dictation = shift.split('\n').filter((line) => /dictation/.test(line));

    expect(dictation).toHaveLength(1);
    expect(dictation[0]).toMatch(/soon: true/);
    expect(shift).toMatch(/say\('soon in the app'\)/);
  });

  it('reads the intro of the block as well', () => {
    expect(said.some((phrase) => /the phone and the web never argue about a figure/.test(phrase))).toBe(true);
  });

  it('keeps what the web does in the main block', () => {
    expect(said.some((phrase) => /hours and money tick on screen/.test(phrase))).toBe(true);
    expect(said.some((phrase) => /the shift starts and ends itself/.test(phrase))).toBe(true);
    expect(said.some((phrase) => /Shift templates/.test(phrase))).toBe(true);
  });
});

describe('the schedule by link', () => {
  it('is on the landing, on the roadmap and in «What’s new»', () => {
    expect(read('src/components/landing/landing.tsx')).toMatch(/say\('Schedule by link'\)/);
    expect(read('src/app/roadmap/page.tsx')).toMatch(/title: 'График по ссылке'/);
    expect(RELEASES.some((release) => release.title === 'Schedule by link')).toBe(true);
  });
});

describe('«What’s new»', () => {
  it('says every entry in both languages', () => {
    const phrases = RELEASES.flatMap((release) => [release.title, ...release.points]);
    const missing = phrases.filter((phrase) => !(phrase in RU) || !(phrase in UK));

    expect(missing).toEqual([]);
  });

  it('goes newest first', () => {
    const dates = RELEASES.map((release) => release.date);

    expect(dates).toEqual([...dates].sort().reverse());
  });

  it('opens for somebody who is not signed in, rather than sending them to the sign-in form', () => {
    // Drawn the way the build draws it, with nobody signed in: the app's
    // frame would be its skeleton and then the sign-in form.
    const html = renderToStaticMarkup(createElement(WhatsNewPage));

    expect(html).toContain('Schedule by link');
    expect(html).toContain('href="/login"');
    expect(html).not.toMatch(/skeleton/i);
  });
});
