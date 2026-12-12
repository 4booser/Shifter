import { readFileSync } from 'node:fs';
import path from 'node:path';

/*
 * The files that stay in both clients rather than in shared/, and why each
 * one does: the bank's client holds fetch and the token, which shared/ must
 * never see; the palette holds a zustand store and the client's own API. They
 * are meant to say the same thing in two places, and this is what notices
 * when they stop.
 *
 * Imports and comments are allowed to differ, since each client names its
 * own modules and explains itself to its own reader. Everything else must
 * match token for token.
 */
const TWINS: [web: string, mobile: string][] = [
  ['web/src/lib/mono/mono-api.ts', 'mobile/src/lib/mono-api.ts'],
  ['web/src/lib/settings/palette.ts', 'mobile/src/store/palette.ts'],
];

const ROOT = path.resolve(import.meta.dirname, '..', '..');

const read = (file: string): string => readFileSync(path.join(ROOT, file), 'utf8');

/** The code without what the two copies may say differently. */
const bare = (source: string): string =>
  source
    .replace(/\/\*[\s\S]*?\*\//g, '')
    // A line comment begins at the start of a line or after a space, so an
    // address such as https://api.monobank.ua is left alone.
    .replace(/(^|\s)\/\/.*$/gm, '$1')
    .replace(/^\s*import\s[\s\S]*?;\s*$/gm, '')
    .replace(/^\s*'use client';\s*$/gm, '')
    .split('\n')
    .map((line) => line.trim())
    .filter((line) => line !== '')
    .join('\n');

describe('the files both clients keep a copy of', () => {
  it.each(TWINS)('%s says what %s says', (web, mobile) => {
    expect(bare(read(mobile))).toBe(bare(read(web)));
  });

  it('lets imports and comments differ, and nothing else', () => {
    const web = "'use client';\nimport { a } from '@/lib/mono/mono';\n/** One. */\nexport const x = a('https://api.monobank.ua');\n";
    const phone = "import {\n  a,\n} from '@/lib/mono';\n\n// Two.\nexport const x = a('https://api.monobank.ua'); // here\n";

    expect(bare(phone)).toBe(bare(web));
    expect(bare(phone.replace('monobank', 'privat'))).not.toBe(bare(web));
  });
});
