/* Where the app goes when it was handed the address: only ever to a page of its own. */
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { HOME, loginFor, safeReturnUrl } from '@/lib/auth/return-url';
import { ownPath } from '@/lib/navigation/own-path';

interface Cases {
  own: string[];
  not_own: string[];
}

/** The cases the phone runs too, through its own alias onto the same file. */
const CASES: Cases = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/navigation/own-path.cases.json'), 'utf8'),
);

const SITE = 'https://shifter.ink';

/** Whether following this from a page of the site stays on the site, as a browser reads addresses. */
const staysOnSite = (address: string, site: string = SITE): boolean =>
  address.startsWith('/') && !address.startsWith('//') && new URL(address, site).origin === site;

describe('a path of the app’s own', () => {
  it('has cases to run', () => {
    expect(CASES.own.length).toBeGreaterThan(5);
    expect(CASES.not_own.length).toBeGreaterThan(20);
  });

  it.each(CASES.own)('is %j', (address) => {
    expect(ownPath(address)).toBe(address);
  });

  it.each(CASES.not_own)('is not %j', (address) => {
    expect(ownPath(address)).toBeNull();
  });

  it.each([undefined, null, 7, true, {}, ['/dashboard'], () => '/dashboard'])('is not %j, which is no text at all', (value) => {
    expect(ownPath(value)).toBeNull();
  });
});

describe('the page to come back to after signing in', () => {
  it('is the page that was asked for, when it is one of the site’s', () => {
    expect(safeReturnUrl('/stats?p=1', SITE)).toBe('/stats?p=1');
    expect(safeReturnUrl('/join?code=ABC123', SITE)).toBe('/join?code=ABC123');
    expect(safeReturnUrl('/schedule#week', SITE)).toBe('/schedule#week');
    expect(safeReturnUrl('/', SITE)).toBe('/');
  });

  it.each(['/\\x.org', '/%5Cx.org', '/\t/x.org', '//x.org', 'https://x.org'])(
    'is the dashboard when it was asked for %j',
    (address) => {
      expect(safeReturnUrl(address, SITE)).toBe('/dashboard');
    },
  );

  it.each(CASES.not_own)('is the dashboard for %j', (address) => {
    expect(safeReturnUrl(address, SITE)).toBe(HOME);
  });

  it('is the dashboard when nothing was asked for', () => {
    expect(safeReturnUrl(null, SITE)).toBe(HOME);
    expect(safeReturnUrl(undefined, SITE)).toBe(HOME);
    expect(safeReturnUrl('', SITE)).toBe(HOME);
  });

  it.each(CASES.own)('stays on the site for %j', (address) => {
    const landing = safeReturnUrl(address, SITE);

    // Followed, not swapped for the dashboard — unless the dashboard is what was asked for.
    if (address !== HOME) expect(landing).not.toBe(HOME);

    expect(staysOnSite(landing)).toBe(true);
  });

  it('is told where to fall back to', () => {
    expect(safeReturnUrl('//x.org', SITE, '/login')).toBe('/login');
  });

  it('judges by the site it is on, whatever its address', () => {
    for (const site of ['http://localhost:5208', 'http://127.0.0.1:5340', 'https://www.shifter.ink']) {
      expect(safeReturnUrl('/stats?p=1', site)).toBe('/stats?p=1');
      expect(safeReturnUrl('//x.org', site)).toBe(HOME);
    }

    // No site to judge by is no reason to go anywhere but home.
    expect(safeReturnUrl('/stats', 'not an origin')).toBe(HOME);
  });

  it('never leads off the site, whatever it is handed', () => {
    // Every address that can be put together from the pieces an address is
    // read by, four at a time. Whatever comes back is followed from a page of
    // the site, so it is read the way a browser would read it there.
    const pieces = [
      '/', '//', '\\', '.', '..', '%2e', '%2F', '%5c', '%09', '%25',
      '\t', ' ', ':', '@', '?', '#', 'x.org', 'https:',
    ];

    let tried = 0;
    const led: string[] = [];

    const walk = (address: string, left: number) => {
      tried++;

      const landing = safeReturnUrl(address, SITE);

      if (!staysOnSite(landing) || ownPath(landing) === null) led.push(`${JSON.stringify(address)} → ${landing}`);

      if (left > 0) for (const piece of pieces) walk(address + piece, left - 1);
    };

    walk('', 4);

    expect(tried).toBeGreaterThan(100_000);
    expect(led.slice(0, 20)).toEqual([]);
  }, 60_000);
});

describe('the way back from the sign-in page', () => {
  it('keeps what the address asked for, so it is still asked after signing in', () => {
    const url = loginFor('/gigs', '?report=abcdefghjkmn');

    expect(url).toBe('/login?returnUrl=%2Fgigs%3Freport%3Dabcdefghjkmn');
    expect(safeReturnUrl(new URL(url, 'https://shifter.test').searchParams.get('returnUrl'), 'https://shifter.test')).toBe(
      '/gigs?report=abcdefghjkmn',
    );
    expect(loginFor('/dashboard')).toBe('/login?returnUrl=%2Fdashboard');
  });
});
