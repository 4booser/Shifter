'use client';

import { forgetPerson } from '@/lib/auth/device';
import { PASSWORD_TOO_LONG, PASSWORD_TOO_SHORT } from '@/lib/auth/password';
import { loginFor } from '@/lib/auth/return-url';
import { AUTH_BASE, AUTH_PATHS, accountOf } from '@/lib/auth/session';
import { translate } from '@/lib/i18n';
import { useSettings } from '@/lib/settings/store';

/** The one place requests go through: attaches the bearer token, renews the session in place on a 401 and… */

export interface AuthResponse {
  access_token: string;
  refresh_token: string;
  expires_at: string;
}

export interface ApiError {
  status: number;
  error: string;
  /** Machine name for the dictionary; most errors have none yet. */
  code?: string | null;
  message: string;
}

const SESSION_KEY = 'shifter.session';

export class HttpError extends Error {
  constructor(
    readonly status: number,
    message: string,
    readonly code: string | null = null,
    /** Seconds from Retry-After, where the server named a wait. */
    readonly retryAfter: number | null = null,
  ) {
    super(message);
  }
}

export function readSession(): AuthResponse | null {
  if (typeof localStorage === 'undefined') return null;

  const raw = localStorage.getItem(SESSION_KEY);

  if (!raw) return null;

  try {
    return JSON.parse(raw) as AuthResponse;
  } catch {
    localStorage.removeItem(SESSION_KEY);

    return null;
  }
}

/** The account the stored session speaks for, or null when nobody is signed in. */
export function sessionAccount(): string | null {
  return accountOf(readSession()?.access_token);
}

/** Write to storage, or carry on without it. */
export function remember(key: string, value: string): void {
  try {
    localStorage.setItem(key, value);
  } catch {
    // Private browsing and a full quota both land here. The app runs on;
    // what it cannot persist it simply forgets at the end of the session.
  }
}

export function saveSession(response: AuthResponse): void {
  remember(SESSION_KEY, JSON.stringify(response));
  forgetPause();
  notifySession();
}

export function clearSession(): void {
  localStorage.removeItem(SESSION_KEY);
  forgetPause();
  notifySession();
}

/** Subscribers hear about sign-in and sign-out; the shell uses it for guards. */
const sessionListeners = new Set<() => void>();

export function onSessionChange(listener: () => void): () => void {
  sessionListeners.add(listener);

  return () => sessionListeners.delete(listener);
}

function notifySession(): void {
  for (const listener of sessionListeners) listener();
}

/**
 * How an attempt to renew the session ended.
 *
 * `later` is an answer that cannot have come from the code that spends the
 * refresh token: a limit asking for a pause, or a proxy or a server that
 * never got as far as reading the request. The token is as good as it was a
 * second ago, so the session stays, and whoever was waiting hears what went
 * wrong instead of being shown the door.
 *
 * `ended` is everything else: the server saying the token is no good, and
 * every answer that leaves it unknown whether the token was spent on the
 * way, which is no answer at all, a 500, a 502 and a 504. A refresh token works
 * once, and the server reads a spent one offered again as a stolen one and
 * signs the account out everywhere. Signing out here alone is the smaller
 * loss.
 */
type Renewal = { outcome: 'renewed' } | { outcome: 'ended' } | { outcome: 'later'; error: unknown };

/** Answered before the request reached anything that could spend the token. */
// Not 502: the proxy says that as well when the request did reach the
// server and the answer was lost on the way back, by which time the token
// may have been spent.
const NEVER_READ = new Set([408, 429, 503]);

/** Shares one refresh between everything in this tab that hits a 401 at the same time. */
let inFlightRefresh: Promise<Renewal> | null = null;

/** Until when the server asked not to be asked again, and what it said then. */
let pause: { until: number; error: unknown } | null = null;

/** No pause is honoured for longer than this, whatever the header says. */
const LONGEST_PAUSE_SECONDS = 300;

/** The name every tab of this site takes its turn at renewing under. */
const RENEWAL_LOCK = 'shifter-refresh';

/**
 * Runs `renew` while no other tab of this site is renewing. The tabs share one
 * session in storage, and so one refresh token: two of them spending it at
 * once would have the second offer a spent token, which the server answers by
 * refusing it. A browser without Web Locks runs it as it is, one renewal per
 * tab, which is how every tab behaved before, and tells it so: it may be the
 * second of two.
 */
function inTurn(renew: (inLock: boolean) => Promise<Renewal>): Promise<Renewal> {
  const locks = typeof navigator === 'undefined' ? undefined : navigator.locks;

  if (locks === undefined || typeof locks.request !== 'function') return renew(false);

  return locks.request(RENEWAL_LOCK, () => renew(true)) as Promise<Renewal>;
}

/** How long a tab renewing without the lock waits, once refused, for a pair another tab may be storing. */
const SPENT_WAIT_MS = 2_000;

/**
 * Renews the session that `used` belongs to: the access token the request that
 * was refused went out with. Read again once it is this tab's turn, since
 * another tab may have renewed it meanwhile, and then this one only has to go
 * again with what that tab stored.
 *
 * Without the lock, another tab may have spent the same token a moment ago and
 * not yet stored what it got for it, so a refusal is held a little before it
 * ends the session.
 */
async function renew(used: string | null, inLock: boolean): Promise<Renewal> {
  const session = readSession();

  if (session === null) return { outcome: 'ended' };

  if (used !== null && session.access_token !== used) return { outcome: 'renewed' };

  try {
    const response = await fetch(AUTH_PATHS.refresh, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ refresh_token: session.refresh_token }),
    });

    if (response.ok) {
      // Stored before the lock is let go, so the next tab in line reads it.
      saveSession((await response.json()) as AuthResponse);

      return { outcome: 'renewed' };
    }

    if (NEVER_READ.has(response.status)) {
      const error = await errorFrom(response);

      if (error.retryAfter !== null) {
        pause = {
          until: Date.now() + Math.min(error.retryAfter, LONGEST_PAUSE_SECONDS) * 1000,
          error,
        };
      }

      return { outcome: 'later', error };
    }

    return (await renewedElsewhere(session, inLock)) ? { outcome: 'renewed' } : { outcome: 'ended' };
  } catch {
    // Nothing came back, or nothing that could be read. The request may
    // have been answered all the same, and the token with it.
    return (await renewedElsewhere(session, inLock)) ? { outcome: 'renewed' } : { outcome: 'ended' };
  }
}

/**
 * Whether another tab stored a newer pair while this one was asking. Without
 * Web Locks, or in a tab of the build before them, two tabs can offer one
 * token; the second is refused, and signing out for it would take away the
 * pair the first one just stored for both.
 *
 * The refusal can come back before the first tab's answer does. A tab that
 * renewed without the lock therefore waits up to `SPENT_WAIT_MS` for storage
 * to say the session changed, which another tab's write does through the
 * `storage` event. A tab that held the lock has nobody to wait for: every
 * other tab of this build stores its pair before letting the lock go.
 */
async function renewedElsewhere(offered: AuthResponse, inLock: boolean): Promise<boolean> {
  const moved = (): boolean => {
    const now = readSession();

    return now !== null && now.refresh_token !== offered.refresh_token;
  };

  if (moved() || inLock || typeof window === 'undefined' || typeof window.addEventListener !== 'function') {
    return moved();
  }

  return new Promise<boolean>((resolve) => {
    const done = (): void => {
      clearTimeout(timer);
      window.removeEventListener('storage', heard);
      resolve(moved());
    };

    const heard = (event: StorageEvent): void => {
      // A key of null is storage cleared as a whole: signed out elsewhere.
      if (event.key === SESSION_KEY || event.key === null) done();
    };

    const timer = setTimeout(done, SPENT_WAIT_MS);

    window.addEventListener('storage', heard);
  });
}

async function refreshOnce(used: string | null): Promise<Renewal> {
  // Told to wait, and still waiting: asking again now only gets the same
  // answer and counts against whoever shares this address.
  if (pause !== null) {
    if (Date.now() < pause.until) return { outcome: 'later', error: pause.error };

    pause = null;
  }

  inFlightRefresh ??= (async (): Promise<Renewal> => {
    try {
      return await inTurn((inLock) => renew(used, inLock));
    } catch {
      // The lock itself failed, which says nothing about the token.
      return renew(used, false);
    } finally {
      // Cleared on the next tick so the callers sharing this promise all read
      // it before a new refresh can start.
      setTimeout(() => (inFlightRefresh = null), 0);
    }
  })();

  return inFlightRefresh;
}

/** The server ended the session: this browser forgets the person, keeping what its owner comes back for, and shows the sign-in form. */
async function sessionEnded(): Promise<void> {
  clearSession();
  await forgetPerson({ ended: true });

  if (typeof location !== 'undefined' && !location.pathname.startsWith('/login')) {
    location.assign(loginFor(location.pathname, location.search));
  }
}

/** Signing in afresh makes any pause on renewing beside the point. */
function forgetPause(): void {
  pause = null;
}

async function errorFrom(response: Response): Promise<HttpError> {
  const retryAfter = Number(response.headers.get('Retry-After')) || null;

  try {
    const body = (await response.json()) as Partial<ApiError>;

    if (typeof body.message === 'string')
      return new HttpError(response.status, body.message, body.code ?? null, retryAfter);
  } catch {
    // Not the envelope; fall through to the status text.
  }

  return new HttpError(response.status, response.statusText || 'Something went wrong.', null, retryAfter);
}

/** The coded refusals — sign-in, and a currency the server will not take — spoken in the reader's language. */
export const CODED: Record<string, string> = {
  'auth.invalid': 'Wrong login or password.',
  'auth.code': 'That code did not fit. Codes rotate every 30 seconds.',
  'auth.ticket': 'The code window expired — sign in again.',
  'auth.current': 'The current password did not fit.',
  'auth.reset': 'This link no longer works — ask for a new one.',
  'auth.password.short': PASSWORD_TOO_SHORT,
  'auth.password.long': PASSWORD_TOO_LONG,
  'currency.format': 'A currency is three letters, such as EUR.',
  'currency.unknown': 'No such currency. Use its international code, such as UAH, EUR or PLN.',
};

export function apiErrorMessage(error: unknown): string {
  if (error instanceof HttpError && error.code !== null) {
    if (error.code === 'auth.locked') {
      const minutes = Math.max(1, Math.ceil((error.retryAfter ?? 900) / 60));

      return `${say('Too many attempts. The door is closed; try again in')} ${minutes} ${say('min')}.`;
    }

    if (error.code in CODED) return say(CODED[error.code]);
  }

  // Refused by a limit. Some of them count by the hour, and "a moment" is
  // not what to tell somebody who has fifty minutes to wait.
  if (error instanceof HttpError && error.status === 429) {
    return error.retryAfter !== null && error.retryAfter >= 60
      ? `${say('Too many requests. Try again in')} ${Math.ceil(error.retryAfter / 60)} ${say('min')}.`
      : say('Too many attempts. Wait a moment and try again.');
  }

  /* The server's own words for everything not yet coded — through the dictionary, which is the same shape it… */
  if (error instanceof HttpError) return say(error.message);

  // A request that never landed.
  if (error instanceof TypeError) {
    return `${say('Cannot reach the server. Is it running?')} ${location.origin}`;
  }

  return error instanceof Error ? error.message : say('Something went wrong.');
}

/** The dictionary, read outside React. */
function say(key: string): string {
  return translate(useSettings.getState().settings.language, key);
}

interface RequestOptions {
  method?: string;
  /** Sent as JSON, or as it is when it is a FormData: a file goes up with the same renewal and the same errors as everything else. */
  body?: unknown;
  /** Raw string body, sent as-is (the webhook test box needs this). */
  rawBody?: string;
  signal?: AbortSignal;
  /** Asks the server itself: past the service worker's copy, so offline this throws instead of answering from an old one. */
  fresh?: boolean;
  /** Lets the request outlive the page that made it, for the last save on the way out. Browsers hold such a body to 64 KiB. */
  keepalive?: boolean;
}

/** A file over the same authorized channel. */
export async function apiBlob(path: string): Promise<Blob> {
  let used: string | null = null;

  const call = async (): Promise<Response> => {
    const session = readSession();

    used = session?.access_token ?? null;

    return fetch(path, {
      headers: session === null ? {} : { Authorization: `Bearer ${session.access_token}` },
    });
  };

  let response = await call();

  if (response.status === 401) {
    const renewal = await refreshOnce(used);

    if (renewal.outcome === 'renewed') response = await call();
    else if (renewal.outcome === 'later') throw renewal.error;
  }

  if (!response.ok) throw await errorFrom(response);

  return response.blob();
}

export async function api<T>(path: string, options: RequestOptions = {}): Promise<T> {
  /** The access token the last attempt went out with, so a renewal can tell whether another tab has already made one. */
  let used: string | null = null;

  const call = async (): Promise<Response> => {
    const session = readSession();
    const headers: Record<string, string> = {};

    used = session?.access_token ?? null;

    // A form goes as the browser builds it: the boundary is in the type the
    // browser writes, and a type set here would be one without it.
    const form = options.body instanceof FormData ? options.body : null;

    if (form === null && (options.body !== undefined || options.rawBody !== undefined)) {
      headers['Content-Type'] = 'application/json';
    }

    if (session !== null) headers['Authorization'] = `Bearer ${session.access_token}`;

    return fetch(path, {
      method: options.method ?? (options.body !== undefined || options.rawBody !== undefined ? 'POST' : 'GET'),
      headers,
      body: form ?? options.rawBody ?? (options.body !== undefined ? JSON.stringify(options.body) : undefined),
      signal: options.signal,
      cache: options.fresh === true ? 'no-store' : undefined,
      keepalive: options.keepalive,
    });
  };

  let response = await call();

  // A 401 from a credential check or from refresh itself is the answer, not a
  // stale token: retrying those would loop.
  const isAuthCall = path.startsWith(`${AUTH_BASE}/user/`) || path === AUTH_PATHS.refresh;

  if (response.status === 401 && !isAuthCall) {
    const renewal = await refreshOnce(used);

    if (renewal.outcome === 'renewed') {
      response = await call();
    } else if (renewal.outcome === 'later') {
      // Thrown as it came, so a refusal keeps the wait the server named and
      // a save that ran into it is held for that long instead of dropped.
      throw renewal.error;
    } else {
      await sessionEnded();
    }
  }

  if (!response.ok) throw await errorFrom(response);

  if (response.status === 204) return undefined as T;

  const text = await response.text();

  return (text === '' ? undefined : JSON.parse(text)) as T;
}
