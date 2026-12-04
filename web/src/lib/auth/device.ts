'use client';

/*
 * What a signed-in person leaves in this browser, and taking it away when they
 * go. A browser is often a shared one, a tablet behind a bar or a computer in
 * an office, and the next person to sign in on it must not find the bank
 * token, the statements, the earnings answered from the offline copy or the
 * reminders of the one before.
 *
 * Nothing here imports a store or the request layer, so the request layer can
 * call it when the server ends a session, without a loop between the two.
 */

/** Keys that belong to the person rather than to the browser. Language, theme and the tour stay. */
const PERSONAL_KEYS = new Set([
  'shifter.liveShift',
  'shifter.break',
  'shifter.break.timed',
  'shifter.achievements',
  'shifter.geoNudge',
]);

const PERSONAL_PREFIXES = ['shifter.mono.', 'shifter.bank.', 'shifter.cheer.'];

/**
 * Kept when the server ended the session rather than the person: the clock
 * that is running, which nothing else holds. Its owner is on the way back to
 * the sign-in form, and the clock says whose it is, so nobody else is shown it.
 */
const KEPT_FOR_OWNER = new Set(['shifter.liveShift']);

/** The service worker's copy of answers from the API, named by build: see public/sw.js. */
export const DATA_CACHE_PREFIX = 'shifter-data-';

const isPersonal = (key: string): boolean =>
  PERSONAL_KEYS.has(key) || PERSONAL_PREFIXES.some((prefix) => key.startsWith(prefix));

function clear(storage: Storage | undefined, keep: Set<string>): void {
  if (storage === undefined) return;

  try {
    const keys: string[] = [];

    for (let index = 0; index < storage.length; index += 1) {
      const key = storage.key(index);

      if (key !== null) keys.push(key);
    }

    for (const key of keys) if (isPersonal(key) && !keep.has(key)) storage.removeItem(key);
  } catch {
    // Storage the browser will not let us read holds nothing of ours either.
  }
}

/**
 * Removes the offline copy of API answers: offline, the next person would be
 * shown the last one's. Done at sign-in as well as at sign-out, since the
 * worker can still be putting away an answer that was on its way while the
 * last person signed out.
 */
export async function dropDataCache(): Promise<void> {
  if (typeof caches === 'undefined') return;

  try {
    const names = await caches.keys();

    await Promise.all(names.filter((name) => name.startsWith(DATA_CACHE_PREFIX)).map((name) => caches.delete(name)));
  } catch {
    // A browser without Cache Storage, or one refusing it, kept nothing there.
  }
}

/** Takes this browser off the list of places reminders go. The server row goes with the dead endpoint. */
async function dropPushSubscription(): Promise<void> {
  try {
    if (typeof navigator === 'undefined' || !('serviceWorker' in navigator)) return;

    const registration = await navigator.serviceWorker.getRegistration();
    const subscription = await registration?.pushManager?.getSubscription();

    await subscription?.unsubscribe();
  } catch {
    // Nothing subscribed, or nothing the browser will say about it.
  }
}

/**
 * Forgets the person on this device. `ended` is a session the server ended,
 * with its owner about to sign in again: what they had running stays for them.
 * Days saved without a network stay in either case; each says whose it is.
 */
export async function forgetPerson({ ended = false }: { ended?: boolean } = {}): Promise<void> {
  const keep = ended ? KEPT_FOR_OWNER : new Set<string>();

  clear(typeof localStorage === 'undefined' ? undefined : localStorage, keep);
  clear(typeof sessionStorage === 'undefined' ? undefined : sessionStorage, keep);

  await Promise.all([dropDataCache(), dropPushSubscription()]);
}
