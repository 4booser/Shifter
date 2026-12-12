import type * as Wire from '@/lib/api-schema';

import { api } from './api';

/*
 * The crew's own moves on the schedule tab: taking a colleague's shift that
 * needs covering, handing your own to whoever offered, offering a swap and
 * asking for days off. The phone used to start these (a day can be marked as
 * needing cover) and then send people to the site to finish them, including
 * from the push that says somebody is ready to take the shift.
 */

const TEAMS = '/shifter/v1/teams';

/** As much of a rota entry as it takes to say what can be done about covering it. */
export type CoverEntry = Pick<
  Wire.RotaEntryDto,
  'day_shift_id' | 'member_id' | 'date' | 'needs_cover' | 'is_mine' | 'worked'
> & { offers?: Wire.RotaOfferDto[] };

/** What a shift that needs covering offers the person looking at it. */
export type CoverMove =
  /** Nothing to do: nobody asked, or the day is over. */
  | { kind: 'none' }
  /** Your own shift: who offered to take it, each one a button to hand it over. Empty until somebody does. */
  | { kind: 'hand-over'; offers: Wire.RotaOfferDto[] }
  /** A colleague's shift you have not offered to take yet. */
  | { kind: 'take' }
  /** A colleague's shift you offered to take; the offer can be taken back until it is accepted. */
  | { kind: 'take-back'; offerId: number };

/**
 * The server refuses an offer on a shift already worked, and a day behind
 * today is one nobody can still go and work, so neither gets a button that
 * could only be refused.
 */
export function coverMove(entry: CoverEntry, today: string): CoverMove {
  if (!entry.needs_cover || entry.worked || entry.date < today) return { kind: 'none' };

  // An offer already accepted is the handover that happened, not one to act on.
  const open = (entry.offers ?? []).filter((offer) => !offer.accepted);

  if (entry.is_mine) return { kind: 'hand-over', offers: open.filter((offer) => !offer.is_you) };

  const yours = open.find((offer) => offer.is_you);

  return yours === undefined ? { kind: 'take' } : { kind: 'take-back', offerId: yours.offer_id };
}

/**
 * The shifts a swap can be made of: only what is still ahead, yours on one
 * side and the crew's on the other, and nothing a pending swap already holds.
 * The server refuses a shift promised twice, so offering one would only end
 * in that refusal.
 */
export function swapChoices<T extends Pick<Wire.RotaEntryDto, 'date' | 'worked' | 'is_mine'> & { in_swap?: boolean }>(
  entries: T[],
  today: string,
): { ours: T[]; theirs: T[] } {
  const ahead = entries
    .filter((entry) => entry.date >= today && !entry.worked && entry.in_swap !== true)
    .sort((a, b) => a.date.localeCompare(b.date));

  return { ours: ahead.filter((entry) => entry.is_mine), theirs: ahead.filter((entry) => !entry.is_mine) };
}

/** A request for days off that the server would take: both days set, in order, none behind today. */
export function leaveProblem(from: string, to: string, today: string): string | null {
  const day = /^\d{4}-\d{2}-\d{2}$/;

  if (!day.test(from) || !day.test(to)) return 'Выберите дни';
  if (to < from) return 'Последний день раньше первого';
  if (from < today) return 'Этот день уже прошёл';

  return null;
}

export const teamMoves = {
  offerCover: (teamId: number, dayShiftId: number) =>
    api<Wire.RotaOfferDto>(`${TEAMS}/${teamId}/cover/${dayShiftId}`, { method: 'POST', body: {} }),

  withdrawCover: (teamId: number, offerId: number) =>
    api<void>(`${TEAMS}/${teamId}/cover/offers/${offerId}`, { method: 'DELETE' }),

  /** Hands your shift to the colleague who offered; the server tells them it is theirs. */
  acceptCover: (teamId: number, offerId: number) =>
    api<Wire.AcceptedCoverDto>(`${TEAMS}/${teamId}/cover/offers/${offerId}/accept`, { method: 'POST', body: {} }),

  proposeSwap: (teamId: number, body: Wire.SwapProposeDto) =>
    api<unknown>(`${TEAMS}/${teamId}/swaps`, { method: 'POST', body }),

  /** Answers with the team's requests as they now stand, the new one among them. */
  requestLeave: <T>(teamId: number, body: Wire.LeaveSaveDto) =>
    api<T[]>(`${TEAMS}/${teamId}/planner/leave`, { method: 'POST', body }),
};

/**
 * The team a link names, as a push about one team's rota carries it
 * (`/schedule?team=12`), when the reader is in that team. Anything else is
 * null, and the tab stays on the team it would have opened anyway.
 */
export function linkedTeam(param: unknown, teams: { id: number }[]): number | null {
  const named = Array.isArray(param) ? param[0] : param;

  if (typeof named !== 'string' || !/^\d+$/.test(named)) return null;

  const id = Number(named);

  return teams.some((team) => team.id === id) ? id : null;
}
