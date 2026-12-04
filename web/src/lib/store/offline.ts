'use client';

import { sessionAccount } from '../api/http';
import { DaySave } from '../calendar/models';

/**
 * Day saves that could not reach the server, replayed when it comes back.
 *
 * Each one says whose it is. A browser can change hands with days still
 * waiting, and a day sent under the next person's session would be written
 * into their account, or turned away there and sent again forever. Everything
 * below reads and writes only the days of the account signed in now; the rest
 * wait, untouched and unseen, for their owner to sign in here again.
 */

export interface PendingDay {
  date: string;
  body: DaySave;
  queuedAt: number;
  /** The day as the server last said it when this was edited, which is how only what changed goes over a day that moved since. A copy queued before this was kept has none. */
  base?: DaySave;
  /** The account it was saved under. Filled in by the queue, not by the caller. */
  owner?: string;
  /** Turned down by the server for good (gone, forbidden, malformed): kept for its owner to see, and sent again only when they ask. */
  dead?: boolean;
}

/**
 * A database of its own rather than a new version of the one before, which
 * kept one day per date, whoever saved it. A tab still running the build
 * before holds that one open and would keep an upgrade waiting for as long as
 * it stays open; a second database waits on nobody.
 */
const DB_NAME = 'shifter-offline-2';
const STORE = 'held';
const LEGACY_DB = 'shifter-offline';
const LEGACY_STORE = 'days';

/** Whose the days are that a browser held before days said whose they were. */
const NOBODY = '';

let db: Promise<IDBDatabase> | null = null;

/**
 * Brings days kept by the build before owners in. They are given to the
 * account signed in when they are found, which is a page load of this build:
 * the days were saved by whoever was signed in last, and signing out kept
 * them. Where nobody is signed in their owner cannot be told, and they are
 * kept, but never sent.
 */
export function adopt(legacy: Omit<PendingDay, 'owner'>[], account: string | null): PendingDay[] {
  return legacy.map((entry) => ({ ...entry, owner: account ?? NOBODY }));
}

/** The days of one account, out of everybody's. */
export function ownedBy(entries: PendingDay[], account: string | null): PendingDay[] {
  if (account === null) return [];

  return entries.filter((entry) => entry.owner === account);
}

function run<T>(request: IDBRequest<T>): Promise<T> {
  return new Promise((resolve, reject) => {
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  });
}

/** The database the build before kept, if this browser has one. Never made where there is none. */
function openLegacy(): Promise<IDBDatabase | null> {
  return new Promise((resolve) => {
    const request = indexedDB.open(LEGACY_DB);

    // No such database: opening it would make an empty one, so the making is called off.
    request.onupgradeneeded = () => request.transaction?.abort();
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => resolve(null);
    request.onblocked = () => resolve(null);
  });
}

/**
 * Moves what the build before has waiting into this database. Done on every
 * page load, not once: a tab still on that build can go on saving into it
 * until it is closed.
 */
async function moveLegacy(database: IDBDatabase): Promise<void> {
  // Nobody to give them to yet; the next load with somebody signed in will.
  if (sessionAccount() === null) return;

  const legacy = await openLegacy();

  if (legacy === null) return;

  try {
    if (!legacy.objectStoreNames.contains(LEGACY_STORE)) return;

    const found = (await run(legacy.transaction(LEGACY_STORE).objectStore(LEGACY_STORE).getAll())) as PendingDay[];

    if (found.length === 0) return;

    const held = database.transaction(STORE, 'readwrite').objectStore(STORE);

    for (const entry of adopt(found, sessionAccount())) held.put(entry);

    await new Promise<void>((resolve, reject) => {
      held.transaction.oncomplete = () => resolve();
      held.transaction.onerror = () => reject(held.transaction.error);
    });

    // Taken out of the old one only once it is safely in the new one.
    const store = legacy.transaction(LEGACY_STORE, 'readwrite').objectStore(LEGACY_STORE);

    for (const entry of found) store.delete(entry.date);
  } catch {
    // Left where it is, to be tried again on the next page load.
  } finally {
    legacy.close();
  }
}

function open(): Promise<IDBDatabase> {
  db ??= new Promise<IDBDatabase>((resolve, reject) => {
    const request = indexedDB.open(DB_NAME, 1);

    request.onupgradeneeded = () => {
      request.result.createObjectStore(STORE, { keyPath: ['owner', 'date'] });
    };
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  }).then(
    async (database) => {
      await moveLegacy(database);

      return database;
    },
    (error: unknown) => {
      db = null;

      throw error;
    },
  );

  return db;
}

export const offlineQueue = {
  /** The days the signed-in account has waiting. */
  async all(): Promise<PendingDay[]> {
    const account = sessionAccount();

    if (account === null) return [];

    try {
      const database = await open();

      return ownedBy((await run(database.transaction(STORE).objectStore(STORE).getAll())) ?? [], account);
    } catch {
      // Private browsing can refuse IndexedDB outright; the app still works.
      return [];
    }
  },

  /** True where the day is safely queued, false where the browser refused to hold it. */
  async put(entry: PendingDay): Promise<boolean> {
    const account = sessionAccount();

    // Nobody to hold it for: it could only ever go out under somebody else.
    if (account === null) return false;

    try {
      const database = await open();

      await run(database.transaction(STORE, 'readwrite').objectStore(STORE).put({ ...entry, owner: account }));

      return true;
    } catch {
      return false;
    }
  },

  async remove(date: string): Promise<void> {
    const account = sessionAccount();

    if (account === null) return;

    try {
      const database = await open();

      await run(database.transaction(STORE, 'readwrite').objectStore(STORE).delete([account, date]));
    } catch {
      // Nothing to remove where nothing could be stored.
    }
  },

  /** Every day the signed-in account has waiting goes: for an account that is being deleted. */
  async forget(): Promise<void> {
    for (const { date } of await offlineQueue.all()) await offlineQueue.remove(date);
  },
};
