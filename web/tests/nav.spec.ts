import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { EVERYWHERE, MORE, PRIMARY, inMore, isHere } from '@/components/layout/nav';
import RU from '@/lib/i18n/dictionaries.ru';
import UK from '@/lib/i18n/dictionaries.uk';

/**
 * The first level of navigation, on a phone's tab bar and in the header.
 *
 * Nine destinations shared it, and on a 360px phone the last of them was past
 * the edge of the screen with no way to scroll to it; in the header they made
 * the page wider than the window up to about 1180px.
 */

const everywhere = [...PRIMARY, ...MORE.flatMap((group) => group.items)];

describe('the navigation', () => {
  it('keeps four destinations and «More» on the first level', () => {
    expect(PRIMARY.map((item) => item.href)).toEqual(['/dashboard', '/schedule', '/gigs', '/payouts']);
    expect(PRIMARY.length + 1).toBeLessThanOrEqual(5);
  });

  it('still reaches every page the nine tabs and the account menu reached', () => {
    const hrefs = everywhere.map((item) => item.href);

    for (const page of [
      '/dashboard', '/schedule', '/gigs', '/payouts', '/bank', '/stats', '/assistant', '/wrapped', '/cv',
      '/account', '/roster', '/webhooks', '/whats-new',
    ]) {
      expect(hrefs).toContain(page);
    }
  });

  it('lists each page once', () => {
    const hrefs = everywhere.map((item) => item.href);

    expect(new Set(hrefs).size).toBe(hrefs.length);
  });

  it('says every label and group heading in Russian and Ukrainian', () => {
    const phrases = [...everywhere.map((item) => item.label), ...MORE.map((group) => group.head), 'More', 'Tab bar', 'Main sections'];

    for (const phrase of phrases) {
      expect(RU[phrase], phrase).toBeTruthy();
      expect(UK[phrase], phrase).toBeTruthy();
    }
  });

  it('marks a page and what is under it, never a sibling that shares its first letters', () => {
    expect(isHere('/stats', '/stats')).toBe(true);
    expect(isHere('/stats/year', '/stats')).toBe(true);
    expect(isHere('/statsx', '/stats')).toBe(false);
    expect(isHere('/dashboard', '/stats')).toBe(false);
  });

  it('knows when the page open is one of those under «More»', () => {
    expect(inMore('/cv')).toBe(true);
    expect(inMore('/bank')).toBe(true);
    expect(inMore('/gigs')).toBe(false);
    expect(inMore('/login')).toBe(false);
  });

  it('gives the command palette a second way to the pages that left the first level', () => {
    const palette = readFileSync(join(__dirname, '../src/components/command/palette.tsx'), 'utf8');

    // Built from the same list, so a page cannot be in the navigation and missing from the palette.
    expect(palette).toContain('EVERYWHERE.map(');

    for (const page of ['/cv', '/assistant', '/gigs', '/bank', '/wrapped']) {
      expect(EVERYWHERE.map((item) => item.href)).toContain(page);
    }
  });
});
