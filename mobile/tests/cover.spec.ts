/// <reference types="node" />
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * The crew's moves the phone used to leave to the site: taking a colleague's
 * shift that needs covering, handing your own to whoever offered (where the
 * push «somebody is ready to take your shift» lands), offering a swap and
 * asking for days off. The screen draws from coverMove and calls teamMoves;
 * these hold it to the rota the server sends and to the server's own routes.
 */

const server = vi.hoisted(() => vi.fn(async (_path: string, _options?: unknown): Promise<unknown> => undefined));

vi.mock('@/lib/api', () => ({ api: server }));

import { coverMove, CoverEntry, leaveProblem, linkedTeam, swapChoices, teamMoves } from '@/lib/cover';

const TODAY = '2031-06-10';

const offer = (over: Partial<{ offer_id: number; member_id: number; display_name: string; is_you: boolean; accepted: boolean }>) => ({
  offer_id: 7,
  member_id: 4,
  display_name: 'Борис',
  is_you: false,
  accepted: false,
  ...over,
});

const entry = (over: Partial<CoverEntry>): CoverEntry => ({
  day_shift_id: 9610,
  member_id: 1,
  date: '2031-06-12',
  needs_cover: true,
  is_mine: false,
  worked: false,
  offers: [],
  ...over,
});

beforeEach(() => {
  server.mockReset();
  server.mockImplementation(async () => undefined);
});

describe('what a shift that needs covering offers', () => {
  it('shows the owner who offered to take it, each one a way to hand it over', () => {
    const move = coverMove(
      entry({ is_mine: true, offers: [offer({}), offer({ offer_id: 8, member_id: 5, display_name: 'Ліна' })] }),
      TODAY,
    );

    expect(move).toEqual({
      kind: 'hand-over',
      offers: [offer({}), offer({ offer_id: 8, member_id: 5, display_name: 'Ліна' })],
    });
  });

  it('tells the owner nobody has offered yet, rather than showing nothing', () => {
    expect(coverMove(entry({ is_mine: true }), TODAY)).toEqual({ kind: 'hand-over', offers: [] });
  });

  it('leaves an offer already accepted out: that handover has happened', () => {
    expect(coverMove(entry({ is_mine: true, offers: [offer({ accepted: true })] }), TODAY)).toEqual({
      kind: 'hand-over',
      offers: [],
    });
  });

  it('lets a colleague offer to take it, and take the offer back once made', () => {
    expect(coverMove(entry({}), TODAY)).toEqual({ kind: 'take' });
    expect(coverMove(entry({ offers: [offer({ offer_id: 11, is_you: true })] }), TODAY)).toEqual({
      kind: 'take-back',
      offerId: 11,
    });
  });

  it('lets a colleague offer even when somebody else already has', () => {
    expect(coverMove(entry({ offers: [offer({})] }), TODAY)).toEqual({ kind: 'take' });
  });

  it('offers nothing on a shift nobody asked to cover, one worked, or one whose day is over', () => {
    expect(coverMove(entry({ needs_cover: false }), TODAY)).toEqual({ kind: 'none' });
    expect(coverMove(entry({ worked: true }), TODAY)).toEqual({ kind: 'none' });
    expect(coverMove(entry({ date: '2031-06-09' }), TODAY)).toEqual({ kind: 'none' });
    expect(coverMove(entry({ date: TODAY }), TODAY)).toEqual({ kind: 'take' });
  });

  it('reads a rota without offers, from a server older than them, as nobody having offered', () => {
    expect(coverMove(entry({ is_mine: true, offers: undefined }), TODAY)).toEqual({ kind: 'hand-over', offers: [] });
  });
});

describe('the routes each move calls', () => {
  it('offers to take a shift by its day-shift id', async () => {
    await teamMoves.offerCover(2, 9610);

    expect(server).toHaveBeenCalledWith('/shifter/v1/teams/2/cover/9610', { method: 'POST', body: {} });
  });

  it('takes the offer back by its own id', async () => {
    await teamMoves.withdrawCover(2, 11);

    expect(server).toHaveBeenCalledWith('/shifter/v1/teams/2/cover/offers/11', { method: 'DELETE' });
  });

  it('hands the shift over by accepting the offer', async () => {
    server.mockResolvedValueOnce({ date: '2031-06-12', shift_name: 'Бар', start_time: '18:00', end_time: '02:00', taken_by: 'Борис' });

    expect(await teamMoves.acceptCover(2, 7)).toMatchObject({ taken_by: 'Борис' });
    expect(server).toHaveBeenCalledWith('/shifter/v1/teams/2/cover/offers/7/accept', { method: 'POST', body: {} });
  });

  it('offers a swap of one shift for another', async () => {
    await teamMoves.proposeSwap(2, { my_day_shift_id: 1, their_day_shift_id: 2, note: null });

    expect(server).toHaveBeenCalledWith('/shifter/v1/teams/2/swaps', {
      method: 'POST',
      body: { my_day_shift_id: 1, their_day_shift_id: 2, note: null },
    });
  });

  it('asks for days off, and hands back the list the server answers with', async () => {
    server.mockResolvedValueOnce([{ id: 1, status: 'pending' }]);

    expect(await teamMoves.requestLeave(2, { from: '2031-06-20', to: '2031-06-22', reason: 'весілля' })).toEqual([
      { id: 1, status: 'pending' },
    ]);
    expect(server).toHaveBeenCalledWith('/shifter/v1/teams/2/planner/leave', {
      method: 'POST',
      body: { from: '2031-06-20', to: '2031-06-22', reason: 'весілля' },
    });
  });
});

describe('the server answers to these routes', () => {
  // The routes are written by hand on both sides; the API description the
  // server builds is what says they exist.
  const spec = JSON.parse(
    readFileSync(join(import.meta.dirname, '..', '..', 'shared', 'api', 'openapi.json'), 'utf8'),
  ) as { paths: Record<string, Record<string, unknown>> };

  it.each([
    ['/shifter/v1/teams/{id}/cover/{dayShiftId}', 'post'],
    ['/shifter/v1/teams/{id}/cover/offers/{offerId}', 'delete'],
    ['/shifter/v1/teams/{id}/cover/offers/{offerId}/accept', 'post'],
    ['/shifter/v1/teams/{id}/swaps', 'post'],
    ['/shifter/v1/teams/{id}/planner/leave', 'post'],
  ])('%s %s', (path, method) => {
    const found = Object.entries(spec.paths).find(
      ([written]) => written.replace(/\{[^}]+\}/g, '{}') === path.replace(/\{[^}]+\}/g, '{}'),
    );

    expect(found?.[1][method], path).toBeDefined();
  });
});

describe('a swap and a request for days off', () => {
  it('trades only shifts still ahead: yours on one side, the crew’s on the other, soonest first', () => {
    const rows = [
      { id: 1, date: '2031-06-14', worked: false, is_mine: true },
      { id: 2, date: '2031-06-11', worked: false, is_mine: true },
      { id: 3, date: '2031-06-09', worked: false, is_mine: true },
      { id: 4, date: '2031-06-10', worked: true, is_mine: false },
      { id: 5, date: '2031-06-12', worked: false, is_mine: false },
    ];

    const { ours, theirs } = swapChoices(rows, TODAY);

    expect(ours.map((row) => row.id)).toEqual([2, 1]);
    expect(theirs.map((row) => row.id)).toEqual([5]);
  });

  it('leaves out a shift a pending swap already holds, on either side', () => {
    const rows = [
      { id: 1, date: '2031-06-12', worked: false, is_mine: true, in_swap: true },
      { id: 2, date: '2031-06-13', worked: false, is_mine: true },
      { id: 3, date: '2031-06-12', worked: false, is_mine: false, in_swap: true },
      { id: 4, date: '2031-06-14', worked: false, is_mine: false, in_swap: false },
    ];

    const { ours, theirs } = swapChoices(rows, TODAY);

    expect(ours.map((row) => row.id)).toEqual([2]);
    expect(theirs.map((row) => row.id)).toEqual([4]);
  });

  it('is asked for days set in order and not behind today', () => {
    expect(leaveProblem('2031-06-12', '2031-06-12', TODAY)).toBeNull();
    expect(leaveProblem('', '2031-06-12', TODAY)).toBe('Выберите дни');
    expect(leaveProblem('2031-06-14', '2031-06-12', TODAY)).toBe('Последний день раньше первого');
    expect(leaveProblem('2031-06-09', '2031-06-12', TODAY)).toBe('Этот день уже прошёл');
  });
});

describe('the schedule tab', () => {
  // The tab itself needs a device to draw; what it is built from can be read.
  const screen = readFileSync(join(import.meta.dirname, '..', 'src', 'app', '(tabs)', 'schedule.tsx'), 'utf8');

  it('draws the cover box from the rota through coverMove, with who offered and a button for each', () => {
    expect(screen).toMatch(/coverMove\(entry, todayKey\(\)\)/);
    expect(screen).toMatch(/move\.offers\.map\(\(offer\)/);
    expect(screen).toMatch(/offer\.display_name/);
  });

  it('wires each button to its route', () => {
    for (const call of ['offerCover', 'withdrawCover', 'acceptCover', 'proposeSwap', 'requestLeave']) {
      expect(screen, call).toMatch(new RegExp(`teamMoves\\.${call}[<(]`));
    }
  });
});

describe('the team a push opens the rota on', () => {
  const teams = [{ id: 3 }, { id: 12 }];

  it('is the one the push named, when the reader is in it', () => {
    expect(linkedTeam('12', teams)).toBe(12);
    expect(linkedTeam(['12'], teams)).toBe(12);
  });

  it('is none for a team the reader is not in, or anything that is not a number', () => {
    expect(linkedTeam('99', teams)).toBeNull();
    expect(linkedTeam(undefined, teams)).toBeNull();
    expect(linkedTeam('12abc', teams)).toBeNull();
  });
});
