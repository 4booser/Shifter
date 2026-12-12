import { describe, expect, it } from 'vitest';

import { BOARD_PAGE, boardPath, Gig, withPage } from '@/lib/gigs';

const gig = (id: number, title = `Gig ${id}`) => ({ id, title }) as Gig;

// The board is read a page at a time: a board with every listing in three
// months on it, each carrying its photographs, was megabytes in one answer.
describe('the board, a page at a time', () => {
  it('asks for one page from the start, and for the next from where the last ended', () => {
    expect(boardPath('2026-12-12', '2027-02-28', 'freelance')).toBe(
      `/shifter/v1/gigs?from=2026-12-12&to=2027-02-28&employment=freelance&offset=0&limit=${BOARD_PAGE}`,
    );
    expect(boardPath('2026-12-12', '2027-02-28', 'permanent', BOARD_PAGE)).toBe(
      `/shifter/v1/gigs?from=2026-12-12&to=2027-02-28&employment=permanent&offset=${BOARD_PAGE}&limit=${BOARD_PAGE}`,
    );
  });

  it('asks the server for one trade, since the pages not read yet may hold it too', () => {
    expect(boardPath('2026-12-12', '2027-02-28', 'freelance', BOARD_PAGE, 'bartender')).toBe(
      `/shifter/v1/gigs?from=2026-12-12&to=2027-02-28&employment=freelance&category=bartender&offset=${BOARD_PAGE}&limit=${BOARD_PAGE}`,
    );
  });

  it('adds the next page under what is shown, a listing on both shown once and as it is now', () => {
    expect(withPage([gig(1), gig(2), gig(3)], [gig(3, 'Gig 3, edited'), gig(4)]).map((one) => [one.id, one.title])).toEqual([
      [1, 'Gig 1'],
      [2, 'Gig 2'],
      [3, 'Gig 3, edited'],
      [4, 'Gig 4'],
    ]);
  });
});
