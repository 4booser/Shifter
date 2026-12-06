import { readdirSync, readFileSync } from 'node:fs';
import { basename, join } from 'node:path';

import { describe, expect, it } from 'vitest';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

/**
 * The dictionaries are phrase-keyed object literals, thousands of lines long,
 * and adding a phrase that is already there is silent in JavaScript: the second
 * entry wins and the first becomes dead weight. TypeScript catches it only as
 * a build error somewhere in the middle of a 3 000-line file, which is exactly
 * when nobody is looking.
 *
 * Read from the source rather than the imported object, because by the time it
 * is an object the duplicate has already been collapsed and there is nothing
 * left to find.
 */
/*
 * One file per language now: both used to live in one module imported
 * statically, which shipped 371 kB of translation pairs to every page,
 * including the public ones a stranger opens without an account.
 */
const sources: Record<'RU' | 'UK', string> = {
  RU: readFileSync(join(__dirname, '../src/lib/i18n/dictionaries.ru.ts'), 'utf8'),
  UK: readFileSync(join(__dirname, '../src/lib/i18n/dictionaries.uk.ts'), 'utf8'),
};

/**
 * The keys on one line of a dictionary.
 *
 * Not a regular expression, because two things defeat one. Keys come both
 * quoted ('Record a payment') and bare (Overtime); and a *value* can contain a
 * word followed by a colon — "Аккаунт → Calendar feed:" — which a pattern
 * scanning the whole line reads as a second key. So the line is walked once,
 * quotes are tracked, and only a colon at the top level ends a key.
 *
 * It has to see every pair on a line rather than the first: the weekday
 * abbreviations live seven to a line, and an anchored pattern read one of them
 * and silently allowed six duplicates — which is the failure this file exists
 * to catch.
 */
function keysIn(line: string): string[] {
  const keys: string[] = [];

  let token = '';
  let quoted = false;
  let expecting = true;

  for (let i = 0; i < line.length; i++) {
    const c = line[i];

    if (quoted) {
      if (c === '\\') i++;
      else if (c === "'") quoted = false;
      else token += c;

      continue;
    }

    if (c === "'") {
      quoted = true;
    } else if (c === ':' && expecting) {
      if (token.trim() !== '') keys.push(token.trim());

      token = '';
      expecting = false;
    } else if (c === ',') {
      token = '';
      expecting = true;
    } else if (expecting) {
      token += c;
    }
  }

  return keys;
}

function keysOf(name: 'RU' | 'UK'): string[] {
  const lines = sources[name].split('\n');
  // One dictionary per file, so the opening line is a plain `const`.
  const start = lines.findIndex((line) => line.startsWith(`const ${name}: Dictionary`));

  expect(start, `${name} dictionary not found`).toBeGreaterThan(-1);

  const keys: string[] = [];

  for (let i = start + 1; i < lines.length; i++) {
    if (lines[i].startsWith('export default')) break;

    keys.push(...keysIn(lines[i]));
  }

  return keys;
}

function duplicatesIn(name: 'RU' | 'UK'): string[] {
  const seen = new Set<string>();
  const twice = new Set<string>();

  for (const key of keysOf(name)) {
    if (seen.has(key)) twice.add(key);
    seen.add(key);
  }

  return [...twice].sort();
}

describe('the dictionaries', () => {
  it('says each phrase once in Russian', () => {
    expect(duplicatesIn('RU')).toEqual([]);
  });

  it('says each phrase once in Ukrainian', () => {
    expect(duplicatesIn('UK')).toEqual([]);
  });

  it('translates the same phrases into both languages', () => {
    // A phrase in one dictionary and not the other falls back to the English
    // key, which reads as a bug to anybody using that language.
    const missingFromUk = Object.keys(RU).filter((key) => !(key in UK));
    const missingFromRu = Object.keys(UK).filter((key) => !(key in RU));

    expect({ missingFromUk, missingFromRu }).toEqual({ missingFromUk: [], missingFromRu: [] });
  });

  it('knows every phrase the code asks it for', () => {
    // The checks above compare RU with UK, so a phrase missing from both is
    // invisible to them — and five were, rendering raw English into a Russian
    // interface. This reads the call sites instead.
    // ../../shared as well: the arithmetic both clients read lives outside
    // this one, and a phrase it hands to t() needs an entry here just the same.
    const files = [...walk(join(__dirname, '../src')), ...walk(join(__dirname, '../../shared'))]
      .filter((file) => file.endsWith('.ts') || file.endsWith('.tsx'));

    const missing = new Set<string>();

    for (const file of files) {
      if (file.endsWith('dictionaries.ts')) continue;

      const source = readFileSync(file, 'utf8');

      // Only the literal form. A key built at runtime cannot be checked here,
      // and there are few enough of those to keep in mind.
      for (const [, key] of source.matchAll(/\bt\(\s*'((?:[^'\\]|\\.)*)'/g)) {
        const phrase = key.replace(/\\'/g, "'");

        if (!(phrase in RU) || !(phrase in UK)) missing.add(`${basename(file)}: ${phrase}`);
      }
    }

    expect([...missing].sort()).toEqual([]);
  });

  // Out of reach of the scan above: these arrive as the server's own words
  // through apiErrorMessage, or through a `t` held in a ref.
  it.each([
    // What a limit says when it refuses, worded in http.ts outside any t().
    'Too many attempts. Wait a moment and try again.',
    'Too many requests. Try again in',
    // What a broken server and a missing network are called, the same in http.ts.
    'The server did not answer properly. Your records are safe; try again in a minute.',
    'No connection to the server. Check the internet and try again.',
    // The board's refusals to hand over a contact.
    'A demo account cannot open contacts. Sign up to see them.',
    'A demo account cannot reply to listings. Sign up to reply.',
    'Card does not exist.',
    'Start and end time must differ.',
    'Break must be shorter than the shift.',
    'Break must be shorter than the shift on every weekday.',
    'A weekday is listed more than once.',
    'Shift closed after sixteen hours',
    'Shift closed on schedule',
    'Roster does not exist.',
    'Person does not exist.',
    'A person can keep at most 20 rosters.',
    'A roster holds at most 60 people.',
    'Title is required.',
    'Name is required.',
    'Title must be at most 60 characters.',
    'Name must be at most 40 characters.',
    'Position must be at most 40 characters.',
    'Title holds a character that cannot be shown.',
    'Name holds a character that cannot be shown.',
    'Position holds a character that cannot be shown.',
    'A save holds at most 500 cells.',
    'A shift cannot start and end at the same minute.',
    'That date is outside what a roster can hold.',
    'month must be yyyy-MM.',
    // The scan only reads t('…'), and these are chosen by a ternary inside it.
    'Pick hours and click the days. With none picked, a click opens the cell.',
    'Click a day to set these hours, click it again to clear them.',
    'Press again to remove',
    'Press again to delete',
    'Delete this schedule',
    'Press again: the old link stops working',
    'Issue a new link',
    'Press again to turn it off',
    'Remove opening hours',
    'Delete position',
    'Nobody has working days this month.',
    'Nobody has working days left this month.',
    // The roster's refusals since positions and opening hours came in.
    'Position is required.',
    'A position with that name is already on this roster.',
    'A roster holds at most 20 positions.',
    'Position does not exist.',
    'hours.mode must be none, own or venue.',
    'hours.mode must be inherit or own.',
    'start_time must be HH:mm.',
    'end_time must be HH:mm.',
    'weekday must be from 1 to 7.',
    'pattern.kind must be none, weekdays or cycle.',
    'Usual days need at least one weekday.',
    'A cycle runs 1 to 28 days on and 1 to 28 days off.',
    'from must be yyyy-MM-dd.',
    'start_time and end_time come together.',
    'venue_hours is required.',
    'That month is over.',
    'Schedule by link',
    // The server's answer to a fault of its own, and its refusal of a taken
    // login where a client has not learned the code yet.
    'Internal server error.',
    'User with this login already exists.',
    // A place still on shifts, said from its code and the page's own count.
    '{shifts} still use this place.',
    'Shifts still use this place.',
    'Delete it anyway to remove it from them, or archive it to keep the history.',
    // Chosen by a ternary inside t().
    'None yet. First set up a shift.',
    'None. Pick a shift in the «Shifts» block below, then tap this day.',
    // What the import is told when the server turns a file away.
    'The file must be under 4 MB.',
    'The file needs a header row and at least one row of data.',
    'Say which column holds the date.',
    'Nothing to import.',
    'Too many attempts. Wait a moment and try again.',
    // Everything a swap or a hand-over can be refused with.
    'That shift has already been worked, so it cannot be swapped.',
    'That day has already passed, so the shift cannot be swapped.',
    'That shift is no longer on the calendar, so the swap is off.',
    'That swap has already been answered.',
    'One of those shifts is already in a pending swap.',
    'That shift does not exist.',
    'That shift is no longer there to hand over.',
    'That shift has already been handed over.',
    'Nothing to swap.',
    'That shift is not yours to trade.',
    'Both shifts are yours — that is a move, not a swap.',
    'That person is not in the team.',
    'Only the person asked can accept a swap.',
    'That swap is not yours.',
    'Swap does not exist.',
    'Team does not exist.',
    'Shift does not exist.',
    'You cannot take your own shift.',
    'Nobody is looking to have this shift covered.',
    'That shift has already been worked.',
    'You have already offered to take this shift.',
    'Offer does not exist.',
    'That offer is not yours to withdraw.',
    'That shift is not yours to hand over.',
    'That person has left the team.',
    // Running a team, and time off taken back: a status read from a table,
    // a question chosen by a ternary, and the server's own refusals.
    'Taken back',
    'Called off',
    'You own this team. Leaving hands it to a manager, or else to whoever has been in it longest. Continue?',
    'Nobody else is in this team, so leaving deletes it. Continue?',
    'You are in. If this team is one of your places, pick it under «You, on this rota»: the crew then sees only that place’s shifts.',
    'The crew sees your shifts from every place. Pick the one this team is, and the others stay yours.',
    'The crew sees only the shifts of this place: on the rota, in the hours and in the pooled tips.',
    'That request has already been answered.',
    'Only approved time off can be taken back.',
    'That request is already closed.',
    'Say why the time off is taken back.',
    'That request is not yours.',
    'That request does not exist.',
    'Somebody else has to answer your own request.',
    'Nobody takes the owner out of a team. The team is handed on first.',
    'Only the owner takes out a manager, and only the owner or a manager takes anybody out.',
    'Only the owner renames the team.',
    'Only the owner hands the team on.',
    'Only the owner deletes the team.',
    'The team is yours already.',
    'That place does not exist.',
    'That time off is already over.',
    'The team changed in the meantime. Look again and try once more.',
    // What a password may be: the hint and the two refusals are held in
    // constants every form shares, and the last is sign-in's own bound.
    'At least 8 characters, and no longer than 72 Latin letters or 36 Cyrillic ones.',
    'The password must be at least 8 characters.',
    'The password is too long: at most 72 Latin letters or 36 Cyrillic ones.',
    'The password is too long.',
  ])('translates «%s» either way', (phrase) => {
    expect(RU).toHaveProperty([phrase]);
    expect(UK).toHaveProperty([phrase]);
  });
});

function walk(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = join(dir, entry.name);

    return entry.isDirectory() ? walk(full) : [full];
  });
}
