'use client';

import type * as Wire from '@/lib/api/schema';

import { api } from './http';

/*
 * The shapes below are the server's, generated into shared/api/schema.ts.
 * What is written here is only what the crew's pages know better than the
 * wire does: which words a visibility, a status, a station or a kind can be,
 * and fields a server older than them leaves out.
 */

/**
 * TeamDto. Only the owner is given the invite code; join_approval, whether
 * newcomers wait to be let in, is the owner's alone to see and set;
 * join_requests counts who waits at the door, for the owner and the managers,
 * null for everybody else; pending is true on joining a team that lets people
 * in by hand: the request is made, nothing of the team is open yet.
 */
export interface Team extends Omit<Wire.TeamDto, 'invite_code_expires_at'> {
  /** When the code stops letting people in. Beside the code only. Absent from a server older than the week a code lives. */
  invite_code_expires_at?: string | null;
}

/** Somebody in the team, as everybody in it sees them. can_remove is the server's rule, never worked out here; location_id, which of your places this team is, is set on your own row only. */
export type TeamMember = Wire.TeamMemberDto;

/** Somebody waiting to be let in, as the owner and the managers see them. */
export type JoinRequest = Wire.JoinRequestDto;

/** A team you asked to join and are waiting on. */
export type Waiting = Wire.WaitingDto;

/** Somebody offering to take a shift. Names and dates, never money. */
export type RotaOffer = Wire.RotaOfferDto;

export type Visibility = 'shown' | 'hidden' | 'default';

/** RotaEntryDto. Pay is null for "not shared", never "shared but zero". */
export interface RotaEntry extends Omit<Wire.RotaEntryDto, 'visibility' | 'in_swap'> {
  /** Only ever set on your own shifts. */
  visibility: Visibility | null;
  /** A pending swap already holds it, so no new swap is made of it. Absent from a server older than the flag. */
  in_swap?: boolean;
}

export type AcceptedCover = Wire.AcceptedCoverDto;

/**
 * RotaMemberDto. A trainee is still learning the room: everybody on a shift
 * already knows who is new. share_gigs (whether the crew sees the hours of
 * your gigs), location_id (which of your places this team is, null every
 * place) and trial_ends_on (the flag is the crew's business, the date is
 * yours) are set on your own row only.
 */
export type RotaMember = Wire.RotaMemberDto;

/** MembershipDto. trial_ends_on is when the trial ends, where one was agreed. */
export type Membership = Wire.MembershipDto;

/** MembershipBody: what is left out stays as it is. */
export type MembershipChanges = Partial<Wire.MembershipBody>;

/** The colours a crew is drawn in, in the order the server hands them out. */
export const MEMBER_COLOURS = [
  '#6366F1',
  '#D97706',
  '#0891B2',
  '#DB2777',
  '#65A30D',
  '#A855F7',
  '#059669',
] as const;

export type RotaDay = Wire.RotaDayDto;

/** A crew member busy elsewhere that day. The hours only: what kind of work it is stays with them. only_you marks your own outing, which the crew is not shown because you have not said they may be. */
export type RotaGig = Wire.RotaGigDto;

/** RotaDto. gig_outings are crew members out on the gig board that day, the fact, never the money; needs_second_factor says this account has no second factor, so the crew's shared totals are withheld. */
export interface Rota extends Omit<Wire.RotaDto, 'entries'> {
  entries: RotaEntry[];
}

const TEAMS = '/shifter/v1/teams';

export const teamApi = {
  list: () => api<Team[]>(TEAMS),
  create: (name: string) => api<Team>(TEAMS, { body: { name } }),
  join: (invite_code: string, display_name: string | null) =>
    api<Team>(`${TEAMS}/join`, { body: { invite_code, display_name } }),
  /** Leaving a team, or taking back a request to join one. An owner leaving hands the team on. */
  leave: (id: number) => api<void>(`${TEAMS}/${id}/me`, { method: 'DELETE' }),
  /** Ending the team for everybody. The owner's alone. */
  remove: (id: number) => api<void>(`${TEAMS}/${id}`, { method: 'DELETE' }),
  rename: (id: number, name: string) => api<Team>(`${TEAMS}/${id}`, { method: 'PUT', body: { name } }),
  handOver: (id: number, userId: number) =>
    api<Team>(`${TEAMS}/${id}/owner`, { method: 'POST', body: { user_id: userId } }),
  members: (id: number) => api<TeamMember[]>(`${TEAMS}/${id}/members`),
  removeMember: (id: number, userId: number) =>
    api<TeamMember[]>(`${TEAMS}/${id}/members/${userId}`, { method: 'DELETE' }),
  /** Which of your places this team is; null lets it go. */
  setPlace: (id: number, locationId: number | null) =>
    api<Membership>(`${TEAMS}/${id}/me/location`, { method: 'PUT', body: { location_id: locationId } }),
  rotateCode: (id: number) => api<Team>(`${TEAMS}/${id}/code`, { method: 'POST', body: {} }),
  waiting: () => api<Waiting[]>(`${TEAMS}/waiting`),
  setApproval: (id: number, required: boolean) =>
    api<Team>(`${TEAMS}/${id}/approval`, { method: 'PUT', body: { required } }),
  requests: (id: number) => api<JoinRequest[]>(`${TEAMS}/${id}/requests`),
  approve: (id: number, requestId: number) =>
    api<JoinRequest[]>(`${TEAMS}/${id}/requests/${requestId}/approve`, { method: 'POST', body: {} }),
  decline: (id: number, requestId: number) =>
    api<JoinRequest[]>(`${TEAMS}/${id}/requests/${requestId}`, { method: 'DELETE' }),
  rota: (id: number, from: string, to: string) =>
    api<Rota>(`${TEAMS}/${id}/rota?from=${from}&to=${to}`),
  updateMembership: (
    id: number,
    changes: MembershipChanges,
  ) => api<Membership>(`${TEAMS}/${id}/me`, { method: 'PATCH', body: changes }),
  setVisibility: (dayShiftId: number, visible: boolean | null) =>
    api<void>(`${TEAMS}/shifts/${dayShiftId}/visibility`, { method: 'PUT', body: { visible } }),
  offerCover: (teamId: number, dayShiftId: number) =>
    api<RotaOffer>(`${TEAMS}/${teamId}/cover/${dayShiftId}`, { method: 'POST', body: {} }),
  withdrawCover: (teamId: number, offerId: number) =>
    api<void>(`${TEAMS}/${teamId}/cover/offers/${offerId}`, { method: 'DELETE' }),
  acceptCover: (teamId: number, offerId: number) =>
    api<AcceptedCover>(`${TEAMS}/${teamId}/cover/offers/${offerId}/accept`, {
      method: 'POST',
      body: {},
    }),
};

// ==== The manager's board ====

export type AssignmentStatus = 'draft' | 'published' | 'accepted' | 'declined';

/** The stations a rota is counted by. */
export type PlanRole = 'bar' | 'kitchen' | 'floor' | 'host' | 'support' | 'manager' | '';

export const PLAN_ROLES: { value: PlanRole; label: string; emoji: string }[] = [
  { value: 'bar', label: 'Bar', emoji: '🍸' },
  { value: 'kitchen', label: 'Kitchen', emoji: '🔥' },
  { value: 'floor', label: 'Floor', emoji: '🍽️' },
  { value: 'host', label: 'Host', emoji: '💁' },
  { value: 'support', label: 'Support', emoji: '🧼' },
  { value: 'manager', label: 'Manager', emoji: '🎩' },
];

export interface Assignment extends Omit<Wire.AssignmentDto, 'status' | 'role'> {
  status: AssignmentStatus;
  /** '' where nobody said. Never guessed from the title. */
  role: PlanRole;
}

/** One day's coverage, station by station; unset counts cells on that day with no station recorded. */
export interface CoverageDay extends Omit<Wire.CoverageDayDto, 'roles'> {
  roles: (Omit<Wire.CoverageRoleDto, 'role'> & { role: PlanRole })[];
}

export type PlannerMember = Wire.PlannerMemberDto;

/** A day somebody cannot work; mine is true on the caller's own blocks. */
export type Blocked = Wire.AvailabilityDto;

/** One request for time off. mine: whether this is the caller's own; can_decide: whether the caller can answer it. */
export interface Leave extends Omit<Wire.LeaveDto, 'status' | 'can_revoke' | 'can_withdraw'> {
  /** Revoked and withdrawn are approvals taken back, kept on the list rather than gone. */
  status: 'pending' | 'approved' | 'declined' | 'revoked' | 'withdrawn';
  /** Whether the caller can take back an approval already given. Absent from an older server. */
  can_revoke?: boolean;
  /** Whether the caller can take their own request back. Absent from an older server. */
  can_withdraw?: boolean;
}

/** What the shift going home knows and the shift coming in does not. */
export type Handover = Wire.HandoverDto;

/** Something the room does not have, or something that is broken. Days is how long it has been like this: three weeks is a different conversation. */
export interface StopItem extends Omit<Wire.StopItemDto, 'kind'> {
  kind: 'stop' | 'broken';
}

/** The day's note with what the room is out of. */
export interface HandoverRead extends Omit<Wire.HandoverReadDto, 'stops'> {
  stops: StopItem[];
}

/** One share of the night's pool; percent is the one written on their own shift template. */
export type PoolShare = Wire.PoolShareDto;

/** The night's pool and how it divides. Unallocated is what the percentages do not add up to, often the house's slice. */
export type Pool = Wire.PoolDto;

/** PlannerBoardDto. blocked holds the days the crew said they cannot work, inside the window; coverage the station counts per day, sent only to somebody who plans. */
export interface PlannerBoard extends Omit<Wire.PlannerBoardDto, 'assignments' | 'coverage'> {
  assignments: Assignment[];
  coverage: CoverageDay[];
}

export interface AssignmentSave extends Omit<Wire.AssignmentSaveDto, 'role'> {
  role: PlanRole;
}

/** FillSlotDto. A role of '' goes as null: no station. */
export interface FillSlot extends Omit<Wire.FillSlotDto, 'role'> {
  role: PlanRole;
}

export interface FillResult extends Omit<Wire.FillResultDto, 'placed'> {
  placed: Assignment[];
}

export const plannerApi = {
  board: (teamId: number, from: string, to: string) =>
    api<PlannerBoard>(`${TEAMS}/${teamId}/planner?from=${from}&to=${to}`),

  /** The day's cast in three piles: free to ask, standing, said no. */
  who: (teamId: number, date: string) =>
    api<WhoRead>(`${TEAMS}/${teamId}/planner/who?date=${date}`),
  copyWeek: (teamId: number, weekStart: string) =>
    api<Wire.CopyWeekResultDto>(`${TEAMS}/${teamId}/planner/copy-week?week_start=${weekStart}`, {
      method: 'POST',
    }),
  create: (teamId: number, body: AssignmentSave) =>
    api<Assignment>(`${TEAMS}/${teamId}/planner/assignments`, { body }),
  update: (teamId: number, id: number, body: AssignmentSave) =>
    api<Assignment>(`${TEAMS}/${teamId}/planner/assignments/${id}`, { method: 'PUT', body }),
  remove: (teamId: number, id: number) =>
    api<void>(`${TEAMS}/${teamId}/planner/assignments/${id}`, { method: 'DELETE' }),
  publish: (teamId: number, from: string, to: string) =>
    api<Wire.PublishResultDto>(
      `${TEAMS}/${teamId}/planner/publish?from=${from}&to=${to}`,
      { method: 'POST', body: {} },
    ),
  mine: (teamId: number) => api<Assignment[]>(`${TEAMS}/${teamId}/planner/mine`),
  accept: (teamId: number, id: number, template_id: number) =>
    api<Assignment>(`${TEAMS}/${teamId}/planner/assignments/${id}/accept`, { body: { template_id } }),
  decline: (teamId: number, id: number) =>
    api<Assignment>(`${TEAMS}/${teamId}/planner/assignments/${id}/decline`, { method: 'POST', body: {} }),
  availability: (teamId: number, from: string, to: string) =>
    api<Blocked[]>(`${TEAMS}/${teamId}/planner/availability?from=${from}&to=${to}`),
  /** Blocks a day, or lifts the block when it is already there. */
  toggleAvailability: (teamId: number, date: string, reason: string | null) =>
    api<Blocked[]>(`${TEAMS}/${teamId}/planner/availability`, { body: { date, reason } }),
  /** Drafts one slot onto whoever can take it, lightest week first. */
  fill: (teamId: number, body: FillSlot) =>
    api<FillResult>(
      `${TEAMS}/${teamId}/planner/fill`,
      { body: { ...body, role: body.role === '' ? null : body.role } },
    ),
  pool: (teamId: number, date: string) =>
    api<Pool>(`${TEAMS}/${teamId}/planner/pool?date=${date}`),
  savePool: (teamId: number, date: string, amount: number) =>
    api<Pool>(`${TEAMS}/${teamId}/planner/pool`, { body: { date, amount } }),
  handover: (teamId: number, date: string) =>
    api<HandoverRead>(
      `${TEAMS}/${teamId}/planner/handover?date=${date}`,
    ),
  writeHandover: (teamId: number, date: string, text: string) =>
    api<Handover>(`${TEAMS}/${teamId}/planner/handover`, { body: { date, text } }),
  raiseStop: (teamId: number, kind: 'stop' | 'broken', name: string) =>
    api<StopItem[]>(`${TEAMS}/${teamId}/planner/handover/stops`, { body: { kind, name } }),
  clearStop: (teamId: number, id: number) =>
    api<StopItem[]>(`${TEAMS}/${teamId}/planner/handover/stops/${id}`, { method: 'DELETE' }),
  /** A planner sees the crew's requests; everybody else sees their own. */
  leave: (teamId: number) => api<Leave[]>(`${TEAMS}/${teamId}/planner/leave`),
  requestLeave: (teamId: number, from: string, to: string, reason: string | null) =>
    api<Leave[]>(`${TEAMS}/${teamId}/planner/leave`, { body: { from, to, reason } }),
  decideLeave: (teamId: number, id: number, approve: boolean, note: string | null) =>
    api<Leave[]>(`${TEAMS}/${teamId}/planner/leave/${id}/decision`, { body: { approve, note } }),
  withdrawLeave: (teamId: number, id: number) =>
    api<Leave[]>(`${TEAMS}/${teamId}/planner/leave/${id}`, { method: 'DELETE' }),
  /** Taking back time off already approved, with the reason the person is told. */
  revokeLeave: (teamId: number, id: number, note: string) =>
    api<Leave[]>(`${TEAMS}/${teamId}/planner/leave/${id}/revoke`, { body: { note } }),
  setManager: (teamId: number, userId: number, is_manager: boolean) =>
    api<void>(`${TEAMS}/${teamId}/planner/members/${userId}/manager`, { method: 'PUT', body: { is_manager } }),
};

// ==== Swaps: two shifts, two agreements ====

/** SwapDto. mine is true when the caller is the one who proposed it. */
export interface Swap extends Omit<Wire.SwapDto, 'status'> {
  status: 'pending' | 'accepted' | 'declined' | 'cancelled';
}

export const swapApi = {
  list: (teamId: number) => api<Swap[]>(`${TEAMS}/${teamId}/swaps`),
  propose: (teamId: number, body: Wire.SwapProposeDto) =>
    api<Swap>(`${TEAMS}/${teamId}/swaps`, { body }),
  accept: (teamId: number, id: number) =>
    api<Swap>(`${TEAMS}/${teamId}/swaps/${id}/accept`, { method: 'POST', body: {} }),
  withdraw: (teamId: number, id: number) =>
    api<Swap>(`${TEAMS}/${teamId}/swaps/${id}/withdraw`, { method: 'POST', body: {} }),
};

/** One of the day's cast; trainee, still learning the room, is the fact the asking manager needs most. */
export type WhoRow = Wire.PlannerWhoRowDto;

/** The day's cast in piles; out took a gig that day, hands full without an assignment saying so. */
export type WhoRead = Wire.PlannerWhoDto;
