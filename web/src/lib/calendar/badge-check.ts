'use client';

import { AchievementStats } from './achievements';
import { onWrite, remember } from '@/lib/api/http';

/**
 * When the badges were last worked out, and for whom.
 *
 * Working them out reads every day the account has ever had on the server,
 * so it grows with every year somebody keeps using the app, even though only
 * a few figures come back. It used to run on every load of every page; badges move
 * slowly, and once a day is often enough to notice one that arrived in the
 * background. A day saved from here makes the next check due at once, so a
 * badge somebody has just earned is still celebrated on their next page.
 */
const KEY = 'shifter.badges.checked';

/** How long a check holds. */
export const BADGE_CHECK_MS = 24 * 60 * 60 * 1000;

interface Checked {
  account: string | null;
  at: number;
}

/** The figures of the last check, for the badge wall on the same page. Gone with the stamp. */
let known: AchievementStats | null = null;

/** Counts the writes that made the badges stale, so a check that was out during one knows its figures are older than the write. */
let writes = 0;

/**
 * Writes after which a badge may have moved: a day saved, painted or
 * imported, and anything accepted that puts a shift on somebody's calendar
 * (a planner assignment, a cover, a swap, a gig reply).
 */
const DAY_WRITE = /^\/shifter\/v1\/(days|import)(\/|\?|$)|\/accept$|\/swaps?(\/|$)/;

/** Marks the start of a check: hand it back to `badgesChecked`. */
export function badgeCheckBegun(): number {
  return writes;
}

function read(): Checked | null {
  try {
    const raw = typeof localStorage === 'undefined' ? null : localStorage.getItem(KEY);

    return raw === null ? null : (JSON.parse(raw) as Checked);
  } catch {
    return null;
  }
}

/** Whether the badges of `account` are due to be worked out again. */
export function badgeCheckDue(account: string | null, now = Date.now()): boolean {
  const last = read();

  // A clock set back makes a stamp from the future; that is not a fresh one.
  return last === null || last.account !== account || now - last.at >= BADGE_CHECK_MS || now < last.at;
}

/**
 * Notes a check done just now, unless a day was written while it was out:
 * then its figures are from before that write, and noting them would put the
 * next check, and the badge the write earned, a day away. False then.
 */
export function badgesChecked(account: string | null, stats: AchievementStats, now = Date.now(), began = writes): boolean {
  if (began !== writes) return false;

  known = stats;
  remember(KEY, JSON.stringify({ account, at: now } satisfies Checked));

  return true;
}

/** The figures of the last check made in this tab, unless something has changed since. */
export function knownBadgeStats(): AchievementStats | null {
  return known;
}

/** Makes the next check due now. */
export function badgesStale(): void {
  known = null;
  writes += 1;

  try {
    localStorage.removeItem(KEY);
  } catch {
    // Without storage there is no stamp to drop.
  }
}

// Any day written from this tab may be the one that earns a badge.
onWrite((path) => {
  if (DAY_WRITE.test(path)) badgesStale();
});
