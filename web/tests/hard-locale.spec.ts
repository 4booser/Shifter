import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';

import { describe, expect, it } from 'vitest';

/*
 * Dates and numbers are written in the language the person chose.
 *
 * A locale written into the code — toLocaleDateString('ru'), 'ru-RU' — puts
 * Russian months on a Ukrainian page, and a call with no locale at all writes
 * in the browser's language rather than the app's. The rhythm card on the
 * statistics page said «12 дек.» under a Ukrainian heading that way. Every
 * client source of the web, the phone and shared/ is read for both; the few
 * places that mean a fixed locale are named below with the reason.
 */

const root = join(__dirname, '..', '..');

/** A locale named in the code, and the reason it is meant there. */
const MEANT: Record<string, string> = {
  // Its parts are read back as numbers to place a calendar's times in a zone:
  // nothing it writes is shown, and en-US is the one shape the parser expects.
  'shared/calendar/ics.ts': "new Intl.DateTimeFormat('en-US'",
  // The roadmap is written in Russian only, its date with it.
  'web/src/app/roadmap/page.tsx': "toLocaleDateString('ru-RU')",
  // The speech recogniser's language, picked from the one the person chose.
  'mobile/src/lib/voice.ts': "'uk-UA'",
};

/** The locale given as a literal, or not given at all to a call that writes something. */
const HARD = [
  /\.toLocale(?:Date|Time)?String\(\s*(?:['"`]|undefined\b|\[)/g,
  /\.toLocale(?:Date|Time)?String\(\s*\)/g,
  /\bIntl\.(?:DateTimeFormat|NumberFormat|RelativeTimeFormat|PluralRules|ListFormat|DisplayNames|Collator)\(\s*(?:['"`]|undefined\b|\[)/g,
  // With no locale: the browser's. Asking only for the device's time zone is not writing anything.
  /\bIntl\.(?:DateTimeFormat|NumberFormat|RelativeTimeFormat|PluralRules|ListFormat|DisplayNames|Collator)\(\s*\)(?!\.resolvedOptions\(\)\.timeZone)/g,
  /['"`](?:ru|uk|en)-(?:RU|UA|US|GB)['"`]/g,
];

function sources(dir: string): string[] {
  return readdirSync(join(root, dir), { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile() && /\.tsx?$/.test(entry.name) && !entry.name.endsWith('.d.ts'))
    .filter((entry) => !/node_modules|[\\/]tests?(?:[\\/]|$)|\.expo/.test(entry.parentPath))
    .map((entry) => relative(root, join(entry.parentPath, entry.name)).split('\\').join('/'));
}

/** Every hard locale in the client sources, as «file: the code around it». */
function found(): string[] {
  const hits: string[] = [];

  for (const file of [...sources('web/src'), ...sources('mobile/src'), ...sources('shared')]) {
    const text = readFileSync(join(root, file), 'utf8');

    for (const pattern of HARD) {
      for (const match of text.matchAll(pattern)) {
        const line = text.slice(text.lastIndexOf('\n', match.index) + 1, text.indexOf('\n', match.index));

        if (MEANT[file] !== undefined && line.includes(MEANT[file])) continue;

        hits.push(`${file}: ${line.trim()}`);
      }
    }
  }

  return hits;
}

describe('a locale in the code', () => {
  it('is the chosen language, never one written in', () => {
    expect(found()).toEqual([]);
  });

  it('is still where each named exception says, so a stale one is noticed and dropped', () => {
    for (const [file, code] of Object.entries(MEANT)) {
      expect(readFileSync(join(root, file), 'utf8')).toContain(code);
    }
  });

  it('is caught in the shapes it was written in before', () => {
    // The patterns themselves, held to the lines this replaced.
    const said = [
      "date.toLocaleDateString('ru', { day: 'numeric', month: 'short' })",
      '(Math.round(hours * 2) / 2).toLocaleString(\'ru\')',
      'summary.guests_counted.toLocaleString()',
      "new Intl.NumberFormat('uk-UA')",
      "new Date().toLocaleDateString(undefined, { day: 'numeric', month: 'short' })",
      'new Intl.DateTimeFormat([], { weekday: \'short\' })',
    ];

    for (const line of said) expect(HARD.some((pattern) => new RegExp(pattern.source).test(line))).toBe(true);

    expect(HARD.some((pattern) => new RegExp(pattern.source).test('Intl.DateTimeFormat().resolvedOptions().timeZone'))).toBe(false);
    expect(HARD.some((pattern) => new RegExp(pattern.source).test('value.toLocaleString(lang)'))).toBe(false);
  });
});
