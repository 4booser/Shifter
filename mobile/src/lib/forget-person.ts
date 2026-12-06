import AsyncStorage from '@react-native-async-storage/async-storage';

import { accountOf } from '@/lib/auth-session';
import { GIG_DRAFT_KEY } from '@/lib/gigs';
import { hideShift } from '@/lib/live-activity';
import { forgetWidget } from '@/lib/use-widget';
import { watchForWage } from '@/lib/wage-watch';
import { useAutoStart } from '@/store/autostart';
import { useLive } from '@/store/live';
import { useMono } from '@/store/mono';
import { useOutbox } from '@/store/outbox';

/*
 * What a signed-in person leaves on this phone, and taking it away when they
 * go. A phone is often a shared one, the bar's own or one handed on, and the
 * next person to sign in on it must not find the bank token and statements,
 * the earnings on the widget, the running clock or the edits of the one
 * before, nor have them sent under their own name.
 */

/** The account this phone was last signed in to, so whoever comes next can be told apart from its owner coming back. */
const LAST_ACCOUNT_KEY = 'shifter.account';

const quietly = async (work: Promise<unknown>): Promise<void> => {
  try {
    await work;
  } catch {
    // Storage that will not answer holds nothing to forget.
  }
};

/**
 * The bank and the figures drawn from it: gone whenever the session goes,
 * whoever ended it. A token to somebody's statements is not left behind for
 * a phone nobody is signed in to, nor its watch on their wage.
 */
async function forgetMoney(): Promise<void> {
  // A demo left running would keep the next person's own bank from loading.
  if (useMono.getState().demo) useMono.getState().leaveDemo();

  await quietly(useMono.getState().disconnect());
  await watchForWage(false);
  forgetWidget();
}

/** What a person had going on the phone: a running clock and its card on the lock screen, the hours shifts start themselves at, a listing half-written. */
async function forgetDoings(): Promise<void> {
  const live = useLive.getState();

  // Read first where it was not yet: the alarm a running clock set is known
  // only from what was read.
  if (!live.ready) await live.hydrate();

  useLive.getState().clear();
  await quietly(hideShift());
  await useAutoStart.getState().clear();
  await quietly(AsyncStorage.removeItem(GIG_DRAFT_KEY));
}

/**
 * Forgets the person on this phone. `ended` is a session the server ended,
 * with its owner most likely about to sign in again: the edits waiting for the
 * network and the clock that is running stay for them, each said to be theirs,
 * and go only if somebody else signs in. The bank goes in either case.
 */
export async function forgetPerson({ ended = false }: { ended?: boolean } = {}): Promise<void> {
  await forgetMoney();

  if (ended) return;

  // The account's waiting edits, before the session that says whose they are goes.
  await useOutbox.getState().forget();
  await forgetDoings();
  await quietly(AsyncStorage.removeItem(LAST_ACCOUNT_KEY));
}

/**
 * Called whenever a session begins. Somebody other than the account the phone
 * was last signed in to finds nothing of that account's: what a session ended
 * by the server left for its owner is let go here. The edits waiting for the
 * network are not: each says whose it is, and waits for them.
 */
export async function adoptPhone(accessToken: string): Promise<void> {
  const who = accountOf(accessToken);

  if (who === null) return;

  let last: string | null = null;

  try {
    last = await AsyncStorage.getItem(LAST_ACCOUNT_KEY);
  } catch {
    // Read as nobody's.
  }

  if (last !== null && last !== who) await forgetDoings();

  await quietly(AsyncStorage.setItem(LAST_ACCOUNT_KEY, who));
}
