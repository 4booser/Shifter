import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * Working the badges out reads every day an account has ever had. Once a day
 * is enough for that, per account, and a day written from this tab makes the
 * next check due at once, so a badge just earned is still celebrated.
 */

const DAY = 24 * 60 * 60 * 1000;
const NOW = new Date('2026-12-03T10:00:00Z').getTime();
const STATS = { shifts: 1 } as never;

function storage(): Storage {
  const held = new Map<string, string>();

  return {
    getItem: (key: string) => held.get(key) ?? null,
    setItem: (key: string, value: string) => void held.set(key, value),
    removeItem: (key: string) => void held.delete(key),
    key: (index: number) => [...held.keys()][index] ?? null,
    get length() {
      return held.size;
    },
  } as unknown as Storage;
}

async function fresh() {
  vi.resetModules();

  return {
    check: await import('@/lib/calendar/badge-check'),
    http: await import('@/lib/api/http'),
  };
}

beforeEach(() => {
  vi.unstubAllGlobals();
  vi.stubGlobal('localStorage', storage());
  vi.stubGlobal('location', { pathname: '/dashboard', origin: 'https://example.test', assign: vi.fn() });
});

describe('the badge check', () => {
  it('is due for somebody never checked', async () => {
    const { check } = await fresh();

    expect(check.badgeCheckDue('7', NOW)).toBe(true);
  });

  it('is not due again within a day, even after the page is loaded afresh', async () => {
    const { check } = await fresh();

    check.badgesChecked('7', STATS, NOW);

    // A new load of the page: the module starts over, the stamp is in storage.
    const again = await fresh();

    expect(again.check.badgeCheckDue('7', NOW + DAY - 60_000)).toBe(false);
    expect(again.check.badgeCheckDue('7', NOW + DAY)).toBe(true);
  });

  it('is due for another account at once', async () => {
    const { check } = await fresh();

    check.badgesChecked('7', STATS, NOW);

    expect(check.badgeCheckDue('8', NOW + 1_000)).toBe(true);
  });

  it('is due at once after a day is written from this tab, and not after other writes', async () => {
    const { check, http } = await fresh();

    vi.stubGlobal('fetch', vi.fn(async () => new Response('{}', { status: 200 })));

    check.badgesChecked('7', STATS, NOW);
    await http.api('/shifter/v1/goals', { method: 'PUT', body: {} });

    expect(check.badgeCheckDue('7', NOW + 1_000)).toBe(false);

    await http.api('/shifter/v1/days/2026-12-03', { method: 'PUT', body: {} });

    expect(check.badgeCheckDue('7', NOW + 1_000)).toBe(true);
    expect(check.knownBadgeStats()).toBeNull();
  });

  it('is due after a day is imported or a shift accepted, too', async () => {
    const { check, http } = await fresh();

    vi.stubGlobal('fetch', vi.fn(async () => new Response('{}', { status: 200 })));

    for (const path of ['/shifter/v1/import/csv', '/shifter/v1/teams/3/planner/assignments/9/accept', '/shifter/v1/days/bulk']) {
      check.badgesChecked('7', STATS, NOW);
      await http.api(path, { method: 'POST', body: {} });

      expect(check.badgeCheckDue('7', NOW + 1_000)).toBe(true);
    }
  });

  it('is not noted when a day was written while it was out, so the next page checks again', async () => {
    const { check, http } = await fresh();

    vi.stubGlobal('fetch', vi.fn(async () => new Response('{}', { status: 200 })));

    const began = check.badgeCheckBegun();

    // The sweep is on the wire; the person saves a day meanwhile.
    await http.api('/shifter/v1/days/2026-12-03', { method: 'PUT', body: {} });

    expect(check.badgesChecked('7', STATS, NOW, began)).toBe(false);
    expect(check.badgeCheckDue('7', NOW + 1_000)).toBe(true);
    expect(check.knownBadgeStats()).toBeNull();
  });

  it('is due when the clock was set back past the last check', async () => {
    const { check } = await fresh();

    check.badgesChecked('7', STATS, NOW);

    expect(check.badgeCheckDue('7', NOW - DAY)).toBe(true);
  });
});
