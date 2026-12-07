/** As much of a swap as it takes to tell one still waiting from one that is over. */
export interface SwapDays {
  status: string;
  proposer_date: string;
  target_date: string;
}

/**
 * The swaps that can still be answered.
 *
 * The server calls an offer off once either of its days has gone by, but it
 * does so when the list is read, and a page left open over midnight is still
 * holding yesterday's answer: the button would be there, and all it could do
 * is be refused. Both days count, because a swap takes a shift off both
 * calendars and neither of them may already be behind.
 */
export const answerable = <T extends SwapDays>(swaps: T[], today: string): T[] =>
  swaps.filter(
    (swap) => swap.status === 'pending' && swap.proposer_date >= today && swap.target_date >= today,
  );

/** As much of a rota entry as it takes to say whether it can go into a new swap. */
export interface SwapEntry {
  date: string;
  worked: boolean;
  member_id: number;
  /** A pending swap already holds it. Absent from a server older than the flag. */
  in_swap?: boolean;
}

/**
 * The shifts a new swap can be made of: yours on one side, the crew's on the
 * other. Only what is still ahead, since trading yesterday helps nobody, and
 * nothing a pending swap already holds: the server refuses a shift promised
 * twice, so offering one would only end in that refusal.
 */
export const swapChoices = <T extends SwapEntry>(
  entries: T[],
  you: number | null,
  today: string,
): { ours: T[]; others: T[] } => {
  const free = entries.filter((entry) => entry.date >= today && !entry.worked && entry.in_swap !== true);

  return {
    ours: free.filter((entry) => entry.member_id === you),
    others: free.filter((entry) => entry.member_id !== you),
  };
};

/**
 * The team a link names, as a push about one team's rota carries it
 * (`/schedule?team=12`), when the reader is in that team. Anything else is
 * null, and the page opens on the team it would have anyway.
 */
export const linkedTeam = (search: string, teams: { id: number }[]): number | null => {
  const named = new URLSearchParams(search).get('team');

  if (named === null || !/^\d+$/.test(named)) return null;

  const id = Number(named);

  return teams.some((team) => team.id === id) ? id : null;
};
