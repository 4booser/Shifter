import type { TeamMember } from '@/lib/api/team';

/** What one row of the member list offers the person looking at it. */
export interface MemberActions {
  remove: boolean;
  /** Hand the team over to them: the owner, to anybody else. */
  handOver: boolean;
  /** Let them plan, or stop: the owner, to anybody else. */
  manager: boolean;
}

export const actionsFor = (member: TeamMember, iOwn: boolean): MemberActions => ({
  remove: member.can_remove,
  handOver: iOwn && !member.is_you,
  manager: iOwn && !member.is_owner,
});

/** The places a team can be bound to: your own still in use, and the one it is bound to whatever has become of it. */
export const placeChoices = <P extends { id: number; archived: boolean }>(places: P[], bound: number | null): P[] =>
  places.filter((place) => !place.archived || place.id === bound);
