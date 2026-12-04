/** Somebody in the team, as the server lists them, with what the caller may do about them. */
export interface TeamPerson {
  user_id: number;
  display_name: string;
  colour: string;
  is_owner: boolean;
  is_manager: boolean;
  is_you: boolean;
  joined_at: string;
  /** Whether the caller may take this person out: the server's own rule, never worked out here. */
  can_remove: boolean;
  /** Which of your places this team is. Only on your own row. */
  location_id?: number | null;
}

/** A team as the list of your teams gives it. */
export interface TeamCard {
  id: number;
  name: string;
  is_owner: boolean;
  member_count: number;
  invite_code: string | null;
  invite_code_expires_at?: string | null;
  join_approval?: boolean | null;
  join_requests?: number | null;
}

/** Your own membership, as the server answers a change to it. */
export interface Membership {
  member_id: number;
  location_id?: number | null;
}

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
