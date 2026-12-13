import type * as Wire from '@/lib/api-schema';

/*
 * The team's answers are the server's DTOs, generated into
 * shared/api/schema.ts; the phone picks the fields it reads.
 */

/**
 * Somebody in the team, as the server lists them, with what the caller may do
 * about them. can_remove is the server's own rule, never worked out here;
 * location_id, which of your places this team is, is set only on your own row.
 */
export type TeamPerson = Wire.TeamMemberDto;

/** A team as the list of your teams gives it. */
export type TeamCard = Pick<
  Wire.TeamDto,
  | 'id'
  | 'name'
  | 'is_owner'
  | 'member_count'
  | 'invite_code'
  | 'invite_code_expires_at'
  | 'join_approval'
  | 'join_requests'
>;

/** Your own membership, as the server answers a change to it. */
export type Membership = Pick<Wire.MembershipDto, 'member_id' | 'location_id'>;

/** What one row of the member list offers the person holding the phone. */
export interface PersonActions {
  remove: boolean;
  /** Hand the team over to them: the owner, to anybody else. */
  handOver: boolean;
  /** Let them plan, or stop: the owner, to anybody else. */
  manager: boolean;
}

export const actionsFor = (person: TeamPerson, iOwn: boolean): PersonActions => ({
  remove: person.can_remove,
  handOver: iOwn && !person.is_you,
  manager: iOwn && !person.is_owner,
});

/** Where the code stands: still letting people in until a time, or run out. */
export const codeState = (
  expiresAt: string | null | undefined,
  now: Date = new Date(),
): { open: boolean; until: Date } | null => {
  if (expiresAt === null || expiresAt === undefined) return null;

  const until = new Date(expiresAt);

  return Number.isNaN(until.getTime()) ? null : { open: until > now, until };
};

/** The places a team can be bound to: your own that are still in use, and the one it is bound to whatever has become of it. */
export const placeChoices = <P extends { id: number; archived: boolean }>(places: P[], bound: number | null): P[] =>
  places.filter((place) => !place.archived || place.id === bound);
