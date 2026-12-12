import { beforeEach, describe, expect, it, vi } from 'vitest';

const storage = new Map<string, string>();

vi.stubGlobal('localStorage', {
  getItem: (key: string) => storage.get(key) ?? null,
  setItem: (key: string, value: string) => void storage.set(key, value),
  removeItem: (key: string) => void storage.delete(key),
});

const { BOARD_PAGE, boardUpTo, gigApi, withPage } = await import('@/lib/api/gigs');

import type { Gig } from '@/lib/api/gigs';

const gig = (id: number, title = `Gig ${id}`) => ({ id, title }) as Gig;

/*
 * The board is read a page at a time: a board with every listing in a year on
 * it, each carrying its photographs, was megabytes in one answer.
 */
describe('the board, a page at a time', () => {
  const calls: string[] = [];

  beforeEach(() => {
    calls.length = 0;
    storage.set('shifter.session', JSON.stringify({ access_token: 'a', refresh_token: 'r' }));

    vi.stubGlobal('fetch', async (input: unknown) => {
      calls.push(String(input));

      return new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } });
    });
  });

  it('asks for one page from the start, and for the next from where the last ended', async () => {
    await gigApi.board('2026-12-01', '2026-12-31', 'bartender', ' Київ ', 'freelance');
    await gigApi.board('2026-12-01', '2026-12-31', null, '', 'permanent', BOARD_PAGE);

    expect(calls).toEqual([
      `/shifter/v1/gigs?from=2026-12-01&to=2026-12-31&category=bartender&city=${encodeURIComponent('Київ')}&employment=freelance&offset=0&limit=${BOARD_PAGE}`,
      `/shifter/v1/gigs?from=2026-12-01&to=2026-12-31&employment=permanent&offset=${BOARD_PAGE}&limit=${BOARD_PAGE}`,
    ]);
  });

  it('adds the next page under what is shown, a listing on both shown once and as it is now', () => {
    const shown = [gig(1), gig(2), gig(3)];
    const next = [gig(3, 'Gig 3, edited'), gig(4)];

    expect(withPage(shown, next).map((one) => [one.id, one.title])).toEqual([
      [1, 'Gig 1'],
      [2, 'Gig 2'],
      [3, 'Gig 3, edited'],
      [4, 'Gig 4'],
    ]);
  });
});

/*
 * Reading again after a reply or a hide keeps the pages the reader opened,
 * and the calendar, which sums every day of its month, reads the window whole.
 */
describe('the board, read from the start to a number', () => {
  /** A board of `size` listings, read by offset, with the offsets asked for. */
  const boardOf = (size: number) => {
    const asked: number[] = [];
    const read = async (offset: number) => {
      asked.push(offset);

      return Array.from({ length: Math.max(0, Math.min(BOARD_PAGE, size - offset)) }, (_, index) => gig(offset + index + 1));
    };

    return { asked, read };
  };

  it('reads pages until it has as many as were shown', async () => {
    const { asked, read } = boardOf(BOARD_PAGE * 5);
    const { gigs, more } = await boardUpTo(read, BOARD_PAGE * 2 + 1);

    expect(asked).toEqual([0, BOARD_PAGE, BOARD_PAGE * 2]);
    expect(gigs).toHaveLength(BOARD_PAGE * 3);
    expect(more).toBe(true);
  });

  it('stops where the board ends, and says there is no more', async () => {
    const { asked, read } = boardOf(BOARD_PAGE + 7);
    const { gigs, more } = await boardUpTo(read, 1000);

    expect(asked).toEqual([0, BOARD_PAGE]);
    expect(gigs.map((one) => one.id)).toEqual(Array.from({ length: BOARD_PAGE + 7 }, (_, index) => index + 1));
    expect(more).toBe(false);
  });

  it('ends even when the board keeps answering with the same listings', async () => {
    const asked: number[] = [];
    const { gigs, more } = await boardUpTo(async (offset) => {
      asked.push(offset);

      return Array.from({ length: BOARD_PAGE }, (_, index) => gig(index + 1));
    }, BOARD_PAGE * 3);

    expect(asked).toEqual([0, BOARD_PAGE, BOARD_PAGE * 2]);
    expect(gigs).toHaveLength(BOARD_PAGE);
    expect(more).toBe(true);
  });
});
