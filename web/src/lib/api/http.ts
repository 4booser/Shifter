'use client';

import type * as Wire from '@/lib/api/schema';
import { forgetPerson } from '@/lib/auth/device';
import { PASSWORD_TOO_LONG, PASSWORD_TOO_SHORT } from '@/lib/auth/password';
import { loginFor } from '@/lib/auth/return-url';
import { AUTH_BASE, AUTH_PATHS, accountOf } from '@/lib/auth/session';
import { clientHeaders } from '@/lib/build';
import { translate } from '@/lib/i18n';
import { useSettings } from '@/lib/settings/store';

/** The one place requests go through: attaches the bearer token, renews the session in place on a 401 and… */

export type AuthResponse = Wire.AuthResponseDto;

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
  const was = sessionAccount();

  remember(SESSION_KEY, JSON.stringify(response));
  forgetPause();

  // A renewed token is the same person and what was read for them holds;
  // somebody else signing in must not be handed the last person's reads.
  if (accountOf(response.access_token) !== was) forgetReads();

  notifySession();
}

export function clearSession(): void {
  localStorage.removeItem(SESSION_KEY);
  forgetPause();
  forgetReads();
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

/** How long a tab renewing without the lock waits at least, once refused, for a pair another tab may be storing. */
const SPENT_WAIT_MS = 2_000;

/**
 * How long a renewal is given to come back. A tab that renews without the
 * lock says so in storage for others to see, and a tab refused meanwhile
 * waits on that word for as long as it is younger than this; one left behind
 * by a tab closed mid-renewal stops counting then.
 */
const RENEWAL_TIMEOUT_MS = 15_000;

/** Where each tab renewing without the lock says so: one key per tab, so that two of them starting at once cannot overwrite each other. */
const RENEWING_PREFIX = 'shifter.renewing.';

/** This tab, among the others of this browser. */
const TAB = Math.random().toString(36).slice(2);

/**
 * Says in storage when this tab began offering the session's refresh token,
 * and hands back what takes the word out again: once the pair is stored or
 * the renewal has failed, and not before, since a tab that saw neither the
 * mark nor a new pair would take the session for ended. The token itself is
 * not written: the tabs share one session, and a renewal of an older one is
 * over by the time a newer one is there to renew.
 */
function markRenewing(): () => void {
  const key = RENEWING_PREFIX + TAB;

  remember(key, String(Date.now()));

  return () => {
    try {
      localStorage.removeItem(key);
    } catch {
      // Storage refused: the mark goes stale on its own.
    }
  };
}

/** Until when another tab's renewal may still come back, or 0 when no other tab is renewing. Marks gone stale are swept on the way. */
function othersRenewing(): number {
  let until = 0;

  try {
    const keys: string[] = [];

    for (let index = 0; index < localStorage.length; index += 1) {
      const key = localStorage.key(index);

      if (key?.startsWith(RENEWING_PREFIX) === true && key !== RENEWING_PREFIX + TAB) keys.push(key);
    }

    for (const key of keys) {
      // Anything but a time is no mark this build can read, and goes.
      const ends = Number(localStorage.getItem(key)) + RENEWAL_TIMEOUT_MS || 0;

      if (ends <= Date.now() || ends > Date.now() + RENEWAL_TIMEOUT_MS) localStorage.removeItem(key);
      else until = Math.max(until, ends);
    }
  } catch {
    // No storage to look in: nobody can be seen renewing.
  }

  return until;
}

/**
 * Renews the session that `used` belongs to: the access token the request that
 * was refused went out with. Read again once it is this tab's turn, since
 * another tab may have renewed it meanwhile, and then this one only has to go
 * again with what that tab stored.
 *
 * Without the lock, another tab may have spent the same token a moment ago and
 * not yet stored what it got for it, so a refusal is held before it ends the
 * session, and this tab marks its own renewal for others refused meanwhile.
 */
async function renew(used: string | null, inLock: boolean): Promise<Renewal> {
  const session = readSession();

  if (session === null) return { outcome: 'ended' };

  if (used !== null && session.access_token !== used) return { outcome: 'renewed' };

  const unmark = inLock ? () => undefined : markRenewing();

  try {
    const response = await fetch(AUTH_PATHS.refresh, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', ...clientHeaders() },
      body: JSON.stringify({ refresh_token: session.refresh_token }),
    });

    if (response.ok) {
      // Stored before the lock is let go, so the next tab in line reads it,
      // and before the mark goes, so a tab waiting on it sees the pair.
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

    // Done asking: a tab waiting on this one's mark would wait on a tab that
    // is itself only waiting.
    unmark();

    return (await renewedElsewhere(session, inLock)) ? { outcome: 'renewed' } : { outcome: 'ended' };
  } catch {
    unmark();

    // Nothing came back, or nothing that could be read. The request may
    // have been answered all the same, and the token with it.
    return (await renewedElsewhere(session, inLock)) ? { outcome: 'renewed' } : { outcome: 'ended' };
  } finally {
    unmark();
  }
}

/**
 * Whether another tab stored a newer pair while this one was asking. Without
 * Web Locks, or in a tab of the build before them, two tabs can offer one
 * token; the second is refused, and signing out for it would take away the
 * pair the first one just stored for both.
 *
 * The refusal can come back before the first tab's answer does, and that
 * answer can take its time on a slow network. A tab that renewed without the
 * lock therefore waits for storage to say the session changed, which another
 * tab's write does through the `storage` event: for as long as another tab's
 * mark says it is renewing, up to `RENEWAL_TIMEOUT_MS` from
 * when it began, and `SPENT_WAIT_MS` at least, for a tab of a build that
 * leaves no mark. A tab that held the lock has nobody to wait for: every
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

  const least = Date.now() + SPENT_WAIT_MS;

  return new Promise<boolean>((resolve) => {
    let timer: ReturnType<typeof setTimeout> | undefined;

    const done = (): void => {
      clearTimeout(timer);
      window.removeEventListener('storage', heard);
      resolve(moved());
    };

    // Waits on until the latest of the floor and every other tab's renewal
    // of this token, looked at again whenever a mark comes or goes.
    const check = (): void => {
      const until = Math.max(least, othersRenewing());

      clearTimeout(timer);

      if (Date.now() >= until) done();
      else timer = setTimeout(check, until - Date.now());
    };

    const heard = (event: StorageEvent): void => {
      // A key of null is storage cleared as a whole: signed out elsewhere.
      if (event.key === SESSION_KEY || event.key === null) done();
      else if (event.key.startsWith(RENEWING_PREFIX)) check();
    };

    window.addEventListener('storage', heard);
    check();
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

/** Seconds the server asked to wait, where it named a number of them. */
function retryAfterOf(response: Response): number | null {
  return Number(response.headers.get('Retry-After')) || null;
}

async function errorFrom(response: Response): Promise<HttpError> {
  const retryAfter = retryAfterOf(response);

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

/**
 * The refusals of a webhook's mapping and payload whose English names the
 * field, the position or the template at fault («'amount' is not a number.»),
 * which no translation by code can. The webhook page shows that English
 * beside the translation: the person there has a payload to fix and needs to
 * know where.
 */
const NAMES_THE_FIELD = new Set([
  'webhook.mapping_json',
  'webhook.mapping_divide',
  'webhook.mapping_path',
  'webhook.payload_json',
  'webhook.payload_root',
  'webhook.payload_number',
  'webhook.payload_missing',
  'webhook.payload_date',
  'webhook.payload_time',
  'webhook.position_quantity',
  'webhook.catalogue_unknown',
  'webhook.template_unknown',
]);

/** As apiErrorMessage, with the server's own words added where they name what a translation cannot. */
export function apiErrorWithDetail(error: unknown): string {
  const said = apiErrorMessage(error);

  if (!(error instanceof HttpError) || error.code === null || !NAMES_THE_FIELD.has(error.code)) return said;

  return said === error.message ? said : `${said} (${error.message})`;
}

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

  // The server broke, or a proxy in front of it did, as it does for the
  // minute a deploy takes. Whatever it wrote then is a developer's sentence
  // ("Internal server error.", "Service Unavailable") and says nothing to
  // somebody whose records are all still there.
  if (error instanceof HttpError && error.status >= 500) return say(SERVER_TROUBLE);

  // The server's own words through the dictionary first: where the page has
  // them, they say which field and what about it, which a code shared by many
  // refusals ("field.required") cannot. Where it does not (the server worded
  // it anew, or put a number in it) the code is a key of the dictionary
  // itself (shared/errors.ts lists them), so the page carries no table of
  // them. An English reader, or a code newer than this build, has neither and
  // is shown the server's words as they came.
  if (error instanceof HttpError) {
    const words = say(error.message);

    if (words !== error.message || error.code === null) return words;

    const said = say(error.code);

    return said !== error.code ? said : words;
  }

  // A request that never landed: no network, or nothing answering. Neither
  // the address nor a question about whether the server is running is
  // anything a person on a phone can act on.
  if (error instanceof TypeError) return say(NO_CONNECTION);

  return error instanceof Error ? error.message : say('Something went wrong.');
}

/** What a 5xx is shown as, whatever the server or the proxy wrote. */
export const SERVER_TROUBLE = 'The server did not answer properly. Your records are safe; try again in a minute.';

/** What a request that never landed is shown as. */
export const NO_CONNECTION = 'No connection to the server. Check the internet and try again.';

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
  /**
   * For a read: answered from what the same path returned this many
   * milliseconds ago or less, without asking again. For lists that change
   * only when this person changes them — the catalogues, the profile — which
   * every page used to fetch again on every visit. Any write through `api()`
   * forgets everything read, so a change made here is never hidden by it.
   */
  keep?: number;
}

/** A file over the same authorized channel. */
export async function apiBlob(path: string): Promise<Blob> {
  let used: string | null = null;

  const call = async (): Promise<Response> => {
    const session = readSession();

    used = session?.access_token ?? null;

    return fetch(path, {
      headers: session === null ? clientHeaders() : { Authorization: `Bearer ${session.access_token}`, ...clientHeaders() },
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

/** A 429 on a read is asked again once, after the wait the server named, but never after a wait longer than this. */
const LONGEST_RETRY_SECONDS = 10;

/** A refusal that named no wait is asked again after this long. */
const RETRY_WITHOUT_WAIT_SECONDS = 1;

/** Resolves after `ms`, or rejects the moment `signal` is aborted. */
function waitFor(ms: number, signal: AbortSignal | undefined): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal?.aborted === true) {
      reject(abortReason(signal));

      return;
    }

    const stop = () => {
      clearTimeout(timer);
      reject(abortReason(signal as AbortSignal));
    };
    const timer = setTimeout(() => {
      signal?.removeEventListener('abort', stop);
      resolve();
    }, ms);

    signal?.addEventListener('abort', stop, { once: true });
  });
}

function abortReason(signal: AbortSignal): unknown {
  return signal.reason ?? new DOMException('The request was cancelled.', 'AbortError');
}

/** Whether an error is a request that was cancelled on purpose, which nobody needs to be told about. */
export function isAbort(error: unknown): boolean {
  return error instanceof DOMException && error.name === 'AbortError';
}

/**
 * Sends one request the whole way: the token, a renewal on a 401, one more
 * try of a read the limit turned away, and the error the caller hears. The
 * body comes back as text, so each reader of a shared answer parses an object
 * of its own and none can change what another one holds.
 */
async function send(path: string, options: RequestOptions, signal: AbortSignal | undefined): Promise<string | undefined> {
  const method = options.method ?? (options.body !== undefined || options.rawBody !== undefined ? 'POST' : 'GET');
  /** The access token the last attempt went out with, so a renewal can tell whether another tab has already made one. */
  let used: string | null = null;

  const call = async (): Promise<Response> => {
    const session = readSession();
    const headers: Record<string, string> = clientHeaders();

    used = session?.access_token ?? null;

    // A form goes as the browser builds it: the boundary is in the type the
    // browser writes, and a type set here would be one without it.
    const form = options.body instanceof FormData ? options.body : null;

    if (form === null && (options.body !== undefined || options.rawBody !== undefined)) {
      headers['Content-Type'] = 'application/json';
    }

    if (session !== null) headers['Authorization'] = `Bearer ${session.access_token}`;

    return fetch(path, {
      method,
      headers,
      body: form ?? options.rawBody ?? (options.body !== undefined ? JSON.stringify(options.body) : undefined),
      signal,
      cache: options.fresh === true ? 'no-store' : undefined,
      keepalive: options.keepalive,
    });
  };

  // A 401 from a credential check or from refresh itself is the answer, not a
  // stale token: retrying those would loop.
  const isAuthCall = path.startsWith(`${AUTH_BASE}/user/`) || path === AUTH_PATHS.refresh;

  /** Sends the request, and once more with a renewed token if the one it went out with had expired. */
  const callRenewing = async (): Promise<Response> => {
    const first = await call();

    if (first.status !== 401 || isAuthCall) return first;

    const renewal = await refreshOnce(used);

    if (renewal.outcome === 'renewed') return call();

    // Thrown as it came, so a refusal keeps the wait the server named and
    // a save that ran into it is held for that long instead of dropped.
    if (renewal.outcome === 'later') throw renewal.error;

    await sessionEnded();

    return first;
  };

  let response = await callRenewing();

  // The limit counts every request an account makes, and a page that opens
  // with a dozen reads can meet it while somebody is only moving between
  // tabs. A read asks again once, after the wait the server named: the bucket
  // refills every few seconds, and an empty block on the page is worse than
  // a short delay. A write is never sent twice from here. The offline queue
  // and the save lanes own what happens to a refused write, and they hold
  // it for the wait the error carries.
  if (response.status === 429 && method === 'GET') {
    const wait = retryAfterOf(response) ?? RETRY_WITHOUT_WAIT_SECONDS;

    if (wait <= LONGEST_RETRY_SECONDS) {
      await waitFor(wait * 1000, signal);
      // The token can run out during the wait: the read asked again renews
      // it the same way the first one would have.
      response = await callRenewing();
    }
  }

  if (!response.ok) throw await errorFrom(response);

  if (response.status === 204) return undefined;

  return response.text();
}

function parse<T>(text: string | undefined): T {
  return (text === undefined || text === '' ? undefined : JSON.parse(text)) as T;
}

/** One read on the wire, and how many are waiting for it. */
interface Shared {
  answer: Promise<string | undefined>;
  stop: AbortController;
  /** Readers still waiting for the answer. */
  waiting: number;
  /** Whether any reader came without a way to cancel: then nobody leaving cancels it. */
  held: boolean;
}

/**
 * The reads on the wire, by path. A page and the frame around it and three of
 * its widgets each asked for the same lists as they mounted, and every copy
 * reached a one-core server and the account's request limit. A read asked
 * for while the same one is out now waits for it instead.
 */
const inFlight = new Map<string, Shared>();

/** What each path returned lately, for readers that asked for it with `keep`. */
const kept = new Map<string, { at: number; text: string | undefined }>();

/** Nothing is kept longer than this, whatever a reader asks. */
const LONGEST_KEEP_MS = 5 * 60_000;

/** Moves on with every write, so a read that left before a write cannot be kept as if it came after it. */
let era = 0;

/**
 * Forgets every read: what is kept, and the reads still out, which new
 * readers no longer join. Called around every write and whenever the person
 * signed in changes.
 */
export function forgetReads(): void {
  era += 1;
  inFlight.clear();
  kept.clear();
}

/** Told the path of every write that went through, for whatever keeps something worked out from the data. */
const writeListeners = new Set<(path: string) => void>();

export function onWrite(listener: (path: string) => void): () => void {
  writeListeners.add(listener);

  return () => writeListeners.delete(listener);
}

/** Joins the read of `path` on the wire, or sends it. A reader that cancels leaves; the request itself is cancelled once every reader has. */
function shared<T>(path: string, options: RequestOptions): Promise<T> {
  let entry = inFlight.get(path);

  if (entry === undefined) {
    const stop = new AbortController();
    const started = era;
    const created: Shared = { answer: Promise.resolve(undefined), stop, waiting: 0, held: false };

    created.answer = send(path, options, stop.signal).then(
      (text) => {
        if (started === era) {
          const now = Date.now();

          for (const [key, value] of kept) if (now - value.at > LONGEST_KEEP_MS) kept.delete(key);

          kept.set(path, { at: now, text });
        }

        return text;
      },
    ).finally(() => {
      if (inFlight.get(path) === created) inFlight.delete(path);
    });

    // Every reader may have left by the time it fails; nobody is listening then.
    created.answer.catch(() => undefined);

    inFlight.set(path, created);
    entry = created;
  }

  const read = entry;
  const signal = options.signal;

  read.waiting += 1;

  // A reader that cannot cancel keeps the request on the wire for everybody:
  // the others still leave at once, they just no longer stop it. Rare in
  // practice, since a page that cancels and a background read seldom ask for
  // the very same path at the same moment.
  if (signal === undefined) read.held = true;

  return new Promise<T>((resolve, reject) => {
    let settled = false;

    const leave = () => {
      if (settled) return;

      settled = true;
      read.waiting -= 1;
      reject(abortReason(signal as AbortSignal));

      if (!read.held && read.waiting === 0) {
        if (inFlight.get(path) === read) inFlight.delete(path);

        read.stop.abort();
      }
    };

    if (signal?.aborted === true) {
      leave();

      return;
    }

    signal?.addEventListener('abort', leave, { once: true });

    read.answer.then(
      (text) => {
        if (settled) return;

        settled = true;
        signal?.removeEventListener('abort', leave);

        try {
          resolve(parse<T>(text));
        } catch (error) {
          reject(error);
        }
      },
      (error: unknown) => {
        if (settled) return;

        settled = true;
        signal?.removeEventListener('abort', leave);
        reject(error);
      },
    );
  });
}

export async function api<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const method = options.method ?? (options.body !== undefined || options.rawBody !== undefined ? 'POST' : 'GET');

  if (method !== 'GET') {
    // Whatever was read before a write may be what it changes, and a read
    // that answers while it is out may have been answered either side of it.
    forgetReads();

    try {
      const text = await send(path, options, options.signal);

      for (const listener of writeListeners) listener(path);

      return parse<T>(text);
    } finally {
      forgetReads();
    }
  }

  // Past every copy, the service worker's included: it goes on its own.
  if (options.fresh === true || options.keepalive === true) return parse<T>(await send(path, options, options.signal));

  if (options.keep !== undefined) {
    const hit = kept.get(path);

    if (hit !== undefined && Date.now() - hit.at <= Math.min(options.keep, LONGEST_KEEP_MS)) return parse<T>(hit.text);
  }

  return shared<T>(path, options);
}
