import AsyncStorage from '@react-native-async-storage/async-storage';
import { create } from 'zustand';

import { api, getSession } from '@/lib/api';
import { accountOf } from '@/lib/auth-session';
import { inTurn, tellDay } from '@/lib/day-writes';
import { drain, failureOf, heldDays, Pending, rebaseDay, SendResult, splitByOwner, stamp } from '@/lib/outbox';
import { CalendarDayData, DaySave, DaysResponse, toSavePayload } from '@/lib/types';

const KEY = 'shifter.outbox';

/** Writes the server turned down, kept until somebody has looked at them. */
const REFUSED_KEY = 'shifter.outbox.refused';

interface OutboxState {
  pending: Pending[];
  /** Writes the server refused outright, kept with their days so somebody can look, send again or let go. */
  turnedDown: Pending[];
  /** How many of them there are. */
  refused: number;
  hydrate: () => Promise<void>;
  /** Puts work aside because the network is gone. */
  hold: (entries: Omit<Pending, 'id' | 'at'>[]) => Promise<void>;
  /** Takes a held write back: a later save carried the same edits. */
  release: (slot: string) => Promise<void>;
  /** Tries the backlog, oldest first. Returns how many left the phone. */
  flush: () => Promise<number>;
  /** Gets what is held for a date in before somebody reads or writes it. */
  settle: (date: string) => Promise<void>;
  /** Keeps a write refused where nobody was left to tell. */
  noteRefused: (entry: Omit<Pending, 'id' | 'at'>) => Promise<void>;
  /** Shows the writes of whoever is signed in now, and keeps everybody else's aside. */
  regroup: () => Promise<void>;
  /** Lets the refused writes go. */
  clearRefused: () => Promise<void>;
  /** Puts the refused writes back in the queue and tries them again. */
  retryRefused: () => Promise<number>;
  /** Drops everything held for the account signed in now, waiting and refused: its owner is signing out and said to. */
  forget: () => Promise<void>;
}

let sending: Promise<number> | null = null;
let hydrated = false;

/** Writes held for accounts other than the one signed in: kept on the phone, never sent or shown under this one. */
let others: Pending[] = [];

/** The same for writes turned down. */
let othersRefused: Pending[] = [];

/** Moves on when an account's writes are dropped, so a run that began before cannot put any back. */
let epoch = 0;

/** The account signed in last. A write the server turned back because that session just ended is still that account's. */
let lastAccount: string | null = null;

const account = (): string | null => {
  const now = accountOf(getSession()?.access_token);

  if (now !== null) lastAccount = now;

  return now;
};

/** Storage that cannot throw at the caller. Everybody's writes, the signed-in account's and the rest. */
const keepDown = async (pending: Pending[]) => {
  try {
    await AsyncStorage.setItem(KEY, JSON.stringify([...others, ...pending]));
  } catch {
    // Held in memory either way; it will be tried again on the next change.
  }
};

/** The refused writes on the disk: everybody's. Written before the queue lets go of them, so a killed app has them in one place or both, never in neither. */
const keepRefused = async (mine: Pending[]) => {
  try {
    await AsyncStorage.setItem(REFUSED_KEY, JSON.stringify([...othersRefused, ...mine]));
  } catch {
    // Held in memory either way.
  }
};

/** Without the ones already there: a write refused, sent again and refused again is one write. */
const joined = (kept: Pending[], more: Pending[]): Pending[] => [
  ...kept,
  ...more.filter((entry) => !kept.some((had) => had.id === entry.id)),
];

/** A held day just moved the version under whoever has it open, and they would read that as another device. */
const tellHeld = (entry: Pending, answer: CalendarDayData | undefined) => {
  if (entry.base != null && answer !== undefined) tellDay(entry.days[0], answer);
};

/**
 * A held day refused for its version: the day moved while it waited, which is
 * no reason to lose it. Its edits go again over the day as it stands. Whatever
 * was fought over stays as the server has it and counts as refused, which is
 * what sends somebody to look at that day.
 */
const replay = async (entry: Pending): Promise<SendResult> => {
  const date = entry.days[0];

  try {
    const summary = await api<DaysResponse>(`/shifter/v1/days?from=${date}&to=${date}`);
    const { day, contested } = rebaseDay(
      entry.body as DaySave,
      entry.base as DaySave,
      toSavePayload(summary.days[0]),
    );

    if (day !== null) {
      tellHeld(entry, await api<CalendarDayData>(entry.path, { method: entry.method, body: day }));
    }

    return contested ? 'refused' : 'sent';
  } catch (caught) {
    // Moved again just now: still not a reason to drop it, the next try reads afresh.
    return (caught as { status?: number } | null)?.status === 409 ? 'offline' : failureOf(caught);
  }
};

const send = async (entry: Pending): Promise<SendResult> => {
  try {
    tellHeld(
      entry,
      await api<CalendarDayData>(entry.path, { method: entry.method, body: entry.body ?? undefined }),
    );

    return 'sent';
  } catch (caught) {
    const status = (caught as { status?: number } | null)?.status;

    // Gone is what a removal asked for. Most often the first try did land and
    // its answer was lost on the way back, which a time limit makes likelier.
    if (status === 404 && entry.method === 'DELETE') return 'sent';

    const stale = status === 409 && entry.base != null;

    return stale ? replay(entry) : failureOf(caught);
  }
};

/** The queue behind every write the calendar makes. */
export const useOutbox = create<OutboxState>((set, get) => ({
  pending: [],
  turnedDown: [],
  refused: 0,

  hydrate: async () => {
    // Once: after that memory is ahead of the disk, and reading it back could
    // lose a write held in the moment between.
    if (hydrated) return;

    try {
      const [raw, down] = await Promise.all([AsyncStorage.getItem(KEY), AsyncStorage.getItem(REFUSED_KEY)]);
      const who = account();

      if (raw !== null) {
        const split = splitByOwner(JSON.parse(raw) as Pending[], who);

        others = split.others;
        set({ pending: split.mine });
      }

      if (down !== null) {
        const split = splitByOwner(JSON.parse(down) as Pending[], who);

        othersRefused = split.others;
        set({ turnedDown: split.mine, refused: split.mine.length });
      }

      hydrated = true;
    } catch {
      // A queue that cannot be read has to be forgotten; the alternative is
      // refusing to start.
    }
  },

  hold: async (entries) => {
    // The disk holds other accounts' edits too, and writing the queue back
    // before it was read would put them out.
    if (!hydrated) await get().hydrate();

    const slots = new Set(entries.map((entry) => entry.slot));
    const next = [
      ...get().pending.filter((entry) => entry.slot === undefined || !slots.has(entry.slot)),
      ...stamp(entries.map((entry) => ({ ...entry, owner: account() ?? lastAccount ?? undefined }))),
    ];

    set({ pending: next });
    await keepDown(next);
  },

  release: async (slot) => {
    const next = get().pending.filter((entry) => entry.slot !== slot);

    if (next.length === get().pending.length) return;

    set({ pending: next });
    await keepDown(next);
  },

  flush: () => {
    // One run at a time, and whoever asks meanwhile waits for it: they may be
    // about to read a day that has to have these writes in it.
    sending ??= (async () => {
      const began = epoch;
      const before = get().pending;
      const turned: Pending[] = [];
      const result = await drain(
        before,
        async (entry) => {
          // Its owner let the rest go while this run was out: nothing more of
          // it goes, and the run stops as it would without a network.
          if (epoch !== began) return 'offline';

          const fate = await send(entry);

          if (fate === 'refused') turned.push(entry);

          return fate;
        },
        async (left) => {
          // Its owner let these go while the run was out.
          if (epoch !== began) return;

          const done = new Set(before.slice(0, before.length - left.length).map((entry) => entry.id));
          // Off what is there now: a write can be held or released during a run.
          const next = get().pending.filter((entry) => !done.has(entry.id));
          const down = joined(get().turnedDown, turned);

          set({ pending: next, turnedDown: down, refused: down.length });
          await keepRefused(down);
          await keepDown(next);
        },
      );

      return result.sent;
    })().finally(() => {
      sending = null;
    });

    return sending;
  },

  settle: async (date) => {
    if (heldDays(get().pending).has(date)) await get().flush();
  },

  noteRefused: async (entry) => {
    if (!hydrated) await get().hydrate();

    const down = [
      ...get().turnedDown,
      ...stamp([{ ...entry, owner: account() ?? lastAccount ?? undefined }]),
    ];

    set({ turnedDown: down, refused: down.length });
    await keepRefused(down);
  },

  regroup: async () => {
    if (!hydrated) return;

    // A run under the last account finishes under it first.
    await sending;

    const who = account();
    const split = splitByOwner([...others, ...get().pending], who);
    const down = splitByOwner([...othersRefused, ...get().turnedDown], who);

    others = split.others;
    othersRefused = down.others;
    set({ pending: split.mine, turnedDown: down.mine, refused: down.mine.length });
    await keepRefused(down.mine);
    await keepDown(split.mine);
  },

  clearRefused: async () => {
    set({ turnedDown: [], refused: 0 });
    await keepRefused([]);
  },

  retryRefused: async () => {
    const again = get().turnedDown;

    if (again.length === 0) return 0;

    const next = joined(get().pending, again);

    // Into the queue first: the disk has them in one place or both.
    set({ pending: next });
    await keepDown(next);
    set({ turnedDown: [], refused: 0 });
    await keepRefused([]);

    return get().flush();
  },

  forget: async () => {
    // A phone signed out of before its queue was ever opened still has the
    // other accounts' edits on the disk, kept for their owners.
    if (!hydrated) await get().hydrate();

    epoch += 1;
    set({ pending: [], turnedDown: [], refused: 0 });
    await keepRefused([]);
    await keepDown([]);
  },
}));

/**
 * A day written straight from a screen: in line with the clock's writes, and
 * behind whatever is held for it, which would otherwise go at the same version
 * and leave one of the two refused by this phone's own other hand.
 */
export const putDay = (date: string, payload: DaySave): Promise<CalendarDayData> =>
  inTurn(date, async () => {
    await useOutbox.getState().settle(date);

    return api<CalendarDayData>(`/shifter/v1/days/${date}`, { method: 'PUT', body: payload });
  });
