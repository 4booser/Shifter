'use client';

import { api } from './http';

/** Mirrors TeamDto. */
export interface Team {
  id: number;
  name: string;
  is_owner: boolean;
  member_count: number;
  /** Only the owner is given the code. */
  invite_code: string | null;
  /** When the code stops letting people in. Beside the code only. Absent from a server older than the week a code lives. */
  invite_code_expires_at?: string | null;
  /** Whether newcomers wait to be let in. The owner's alone to see and set. */
  join_approval?: boolean | null;
  /** How many wait at the door, for the owner and the managers; null for everybody else. */
  join_requests?: number | null;
  /** True on joining a team that lets people in by hand: the request is made, nothing of the team is open yet. */
  pending?: boolean;
}

/** Somebody in the team, as everybody in it sees them. */
export interface TeamMember {
  user_id: number;
  display_name: string;
  colour: string;
  is_owner: boolean;
  is_manager: boolean;
  is_you: boolean;
  joined_at: string;
  /** Whether you may take this person out: the server's rule, never worked out here. */
  can_remove: boolean;
  /** Which of your places this team is. Only on your own row. */
  location_id?: number | null;
}

/** Somebody waiting to be let in, as the owner and the managers see them. */
export interface JoinRequest {
  id: number;
  display_name: string;
  requested_at: string;
}

/** A team you asked to join and are waiting on. */
export interface Waiting {
  team_id: number;
  team_name: string;
  requested_at: string;
}

/** Somebody offering to take a shift. Names and dates, never money. */
export interface RotaOffer {
  offer_id: number;
  member_id: number;
  display_name: string;
  is_you: boolean;
  accepted: boolean;
}

export type Visibility = 'shown' | 'hidden' | 'default';

export interface RotaEntry {
  day_shift_id: number;
  member_id: number;
  date: string;
  shift_name: string;
  symbol: string | null;
  colour: string | null;
  member_colour: string;
  start_time: string;
  end_time: string;
  hours: number;
  worked: boolean;
  needs_cover: boolean;
  is_mine: boolean;
  /** Only ever set on your own shifts. */
  visibility: Visibility | null;
  /** Null is "not shared", never "shared but zero". */
  pay: number | null;
  offers: RotaOffer[];
  /** A pending swap already holds it, so no new swap is made of it. Absent from a server older than the flag. */
  in_swap?: boolean;
}

export interface AcceptedCover {
  date: string;
  shift_name: string;
  start_time: string;
  end_time: string;
  taken_by: string;
}

export interface RotaMember {
  member_id: number;
  display_name: string;
  is_you: boolean;
  colour: string;
  hours: number;
  days: number;
  cover_requests: number;
  shares_earnings: boolean;
  earned: number | null;
  hidden: number | null;
  private_by_default: boolean | null;
  /** Whether the crew sees the hours of your gigs. Only on your own row. */
  share_gigs?: boolean | null;
  /** Which of your places this team is. Only on your own row; null is every place. */
  location_id?: number | null;
  /** Still learning the room. Everybody on a shift already knows who is new. */
  trainee: boolean;
  /** Only on your own row: the flag is the crew's business, the date is yours. */
  trial_ends_on?: string | null;
}

export interface Membership {
  member_id: number;
  display_name: string;
  colour: string;
  share_earnings: boolean;
  private_by_default: boolean;
  trainee: boolean;
  /** When the trial ends, where one was agreed. */
  trial_ends_on: string | null;
  share_gigs?: boolean;
  location_id?: number | null;
}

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

export interface RotaDay {
  date: string;
  on_shift: number;
  free: string[];
  hours: number;
  cover_requests: number;
  earned: number | null;
}

/** A crew member busy elsewhere that day. The hours only: what kind of work it is stays with them. */
export interface RotaGig {
  member_id: number;
  date: string;
  start: string;
  end: string;
  /** Your own outing, which the crew is not shown because you have not said they may be. */
  only_you?: boolean;
}

export interface Rota {
  team_id: number;
  team_name: string;
  members: RotaMember[];
  entries: RotaEntry[];
  days: RotaDay[];
  /** Crew members out on the gig board that day — the fact, never the money. */
  gig_outings: RotaGig[];
  /** This account has no second factor, so the crew's shared totals are withheld. */
  needs_second_factor: boolean;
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
    changes: Partial<{
      display_name: string;
      colour: string;
      share_earnings: boolean;
      private_by_default: boolean;
      share_gigs: boolean;
      trainee: boolean;
      trial_ends_on: string | null;
    }>,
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

export interface Assignment {
  id: number;
  user_id: number;
  user_name: string;
  date: string;
  title: string;
  start: string;
  end: string;
  note: string | null;
  status: AssignmentStatus;
  /** '' where nobody said. Never guessed from the title. */
  role: PlanRole;
}

/** One day's coverage, station by station. */
export interface CoverageDay {
  date: string;
  roles: { role: PlanRole; count: number }[];
  /** Cells on that day with no station recorded. */
  unset: number;
}

export interface PlannerMember {
  user_id: number;
  display_name: string;
  colour: string;
  is_owner: boolean;
  is_manager: boolean;
}

export interface Blocked {
  user_id: number;
  date: string;
  reason: string | null;
  /** True on the caller's own blocks. */
  mine: boolean;
}

/** One request for time off. */
export interface Leave {
  id: number;
  user_id: number;
  user_name: string;
  from: string;
  to: string;
  days: number;
  reason: string | null;
  /** Revoked and withdrawn are approvals taken back, kept on the list rather than gone. */
  status: 'pending' | 'approved' | 'declined' | 'revoked' | 'withdrawn';
  decided_by: string | null;
  decided_on: string | null;
  decision_note: string | null;
  /** Whether this is the caller's own request. */
  mine: boolean;
  /** Whether the caller can answer it. */
  can_decide: boolean;
  /** Whether the caller can take back an approval already given. Absent from an older server. */
  can_revoke?: boolean;
  /** Whether the caller can take their own request back. Absent from an older server. */
  can_withdraw?: boolean;
}

/** What the shift going home knows and the shift coming in does not. */
export interface Handover {
  date: string;
  text: string;
  by: string | null;
  updated_at: string | null;
}

/** Something the room does not have, or something that is broken. */
export interface StopItem {
  id: number;
  kind: 'stop' | 'broken';
  name: string;
  raised_by: string;
  raised_on: string;
  /** How long it has been like this. Three weeks is a different conversation. */
  days: number;
  cleared: boolean;
}

/** The night's pool and how it divides. */
export interface PoolShare {
  user_id: number;
  name: string;
  /** The percentage written on their own shift template. */
  percent: number;
  amount: number;
  mine: boolean;
}

export interface Pool {
  date: string;
  amount: number;
  entered_by: string | null;
  shares: PoolShare[];
  /** What the percentages do not add up to. Often the house's slice. */
  unallocated: number;
}

export interface PlannerBoard {
  members: PlannerMember[];
  assignments: Assignment[];
  can_plan: boolean;
  can_grant: boolean;
  /** Days the crew said they cannot work, inside the window. */
  blocked: Blocked[];
  /** Station counts per day. Only sent to somebody who plans. */
  coverage: CoverageDay[];
}

export interface AssignmentSave {
  user_id: number;
  date: string;
  title: string;
  start: string;
  end: string;
  note: string | null;
  role: PlanRole;
}

export const plannerApi = {
  board: (teamId: number, from: string, to: string) =>
    api<PlannerBoard>(`${TEAMS}/${teamId}/planner?from=${from}&to=${to}`),

  /** The day's cast in three piles: free to ask, standing, said no. */
  who: (teamId: number, date: string) =>
    api<WhoRead>(`${TEAMS}/${teamId}/planner/who?date=${date}`),
  copyWeek: (teamId: number, weekStart: string) =>
    api<{ copied: number }>(`${TEAMS}/${teamId}/planner/copy-week?week_start=${weekStart}`, {
      method: 'POST',
    }),
  create: (teamId: number, body: AssignmentSave) =>
    api<Assignment>(`${TEAMS}/${teamId}/planner/assignments`, { body }),
  update: (teamId: number, id: number, body: AssignmentSave) =>
    api<Assignment>(`${TEAMS}/${teamId}/planner/assignments/${id}`, { method: 'PUT', body }),
  remove: (teamId: number, id: number) =>
    api<void>(`${TEAMS}/${teamId}/planner/assignments/${id}`, { method: 'DELETE' }),
  publish: (teamId: number, from: string, to: string) =>
    api<{ published: number; people: number }>(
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
  fill: (
    teamId: number,
    body: { date: string; title: string; start: string; end: string; role: PlanRole; count: number },
  ) =>
    api<{ placed: Assignment[]; wanted: number; shortfall: string | null }>(
      `${TEAMS}/${teamId}/planner/fill`,
      { body: { ...body, role: body.role === '' ? null : body.role } },
    ),
  pool: (teamId: number, date: string) =>
    api<Pool>(`${TEAMS}/${teamId}/planner/pool?date=${date}`),
  savePool: (teamId: number, date: string, amount: number) =>
    api<Pool>(`${TEAMS}/${teamId}/planner/pool`, { body: { date, amount } }),
  handover: (teamId: number, date: string) =>
    api<{ note: Handover; stops: StopItem[] }>(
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

export interface Swap {
  id: number;
  /** True when the caller is the one who proposed it. */
  mine: boolean;
  proposer_name: string;
  target_name: string;
  proposer_date: string;
  proposer_shift: string;
  proposer_start: string;
  proposer_end: string;
  target_date: string;
  target_shift: string;
  target_start: string;
  target_end: string;
  note: string | null;
  status: 'pending' | 'accepted' | 'declined' | 'cancelled';
  created_at: string;
}

export const swapApi = {
  list: (teamId: number) => api<Swap[]>(`${TEAMS}/${teamId}/swaps`),
  propose: (teamId: number, body: { my_day_shift_id: number; their_day_shift_id: number; note: string | null }) =>
    api<Swap>(`${TEAMS}/${teamId}/swaps`, { body }),
  accept: (teamId: number, id: number) =>
    api<Swap>(`${TEAMS}/${teamId}/swaps/${id}/accept`, { method: 'POST', body: {} }),
  withdraw: (teamId: number, id: number) =>
    api<Swap>(`${TEAMS}/${teamId}/swaps/${id}/withdraw`, { method: 'POST', body: {} }),
};

export interface WhoRow {
  user_id: number;
  name: string;
  colour: string;
  detail: string | null;
  /** Still learning the room — the fact the asking manager needs most. */
  trainee: boolean;
}

export interface WhoRead {
  free: WhoRow[];
  busy: WhoRow[];
  away: WhoRow[];
  /** Took a gig that day: hands full without an assignment saying so. */
  out: WhoRow[];
}
