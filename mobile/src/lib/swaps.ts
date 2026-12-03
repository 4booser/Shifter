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
 * does so when the list is read, and a screen left open over midnight is still
 * holding yesterday's answer: the button would be there, and all it could do
 * is be refused. Both days count, because a swap takes a shift off both
 * calendars and neither of them may already be behind.
 */
export const answerable = <T extends SwapDays>(swaps: T[], today: string): T[] =>
  swaps.filter(
    (swap) => swap.status === 'pending' && swap.proposer_date >= today && swap.target_date >= today,
  );
