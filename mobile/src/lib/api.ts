import { t } from '@/lib/i18n';
import { PASSWORD_TOO_LONG, PASSWORD_TOO_SHORT } from '@/lib/password-words';
import Constants from 'expo-constants';
import { Platform } from 'react-native';
import * as SecureStore from 'expo-secure-store';

/** Mirrors the web client's AuthResponse. */
export interface Session {
  access_token: string;
  refresh_token: string;
}

const KEY = 'shifter.session';

/** One secret store for every platform: Keychain/Keystore on the phones, localStorage when the very same bundle… */
export const sessionStore = {
  async load(): Promise<Session | null> {
    try {
      const raw =
        Platform.OS === 'web'
          ? globalThis.localStorage?.getItem(KEY) ?? null
          : await SecureStore.getItemAsync(KEY);

      return raw === null ? null : (JSON.parse(raw) as Session);
    } catch {
      return null;
    }
  },
  async save(session: Session | null): Promise<void> {
    if (Platform.OS === 'web') {
      if (session === null) globalThis.localStorage?.removeItem(KEY);
      else globalThis.localStorage?.setItem(KEY, JSON.stringify(session));

      return;
    }

    if (session === null) await SecureStore.deleteItemAsync(KEY);
    else await SecureStore.setItemAsync(KEY, JSON.stringify(session));
  },
};

/** EXPO_PUBLIC_API_BASE wins (prod, LAN address for a physical phone), app.json extra second, localhost covers… */
export const API_BASE: string =
  process.env.EXPO_PUBLIC_API_BASE
  ?? (Constants.expoConfig?.extra as { apiBase?: string } | undefined)?.apiBase
  ?? 'http://localhost:5208';

export class ApiError extends Error {
  constructor(
    public status: number,
    message: string,
    /** Machine name from the server's envelope; most errors have none yet. */
    public code: string | null = null,
    /** Seconds from Retry-After, where the server named a wait. */
    public retryAfter: number | null = null,
  ) {
    super(message);
  }
}

/**
 * The sentences in the reader's language, keyed by the server's codes: the
 * auth ones, and the reasons an answer to a swap is refused. Without a code a
 * refusal reaches the screen as the server wrote it, in English.
 */
const CODED: Record<string, string> = {
  'auth.invalid': 'Неверный логин или пароль.',
  'auth.code': 'Код не подошёл. Коды меняются каждые 30 секунд.',
  'auth.ticket': 'Окно кода истекло — войдите заново.',
  'auth.current': 'Текущий пароль не подошёл.',
  'auth.reset': 'Ссылка больше не действует — запросите новую.',
  'swap.worked': 'Эта смена уже отработана — обменять её нельзя.',
  'swap.past': 'Этот день уже прошёл — обменять смену нельзя.',
  'swap.gone': 'Этой смены уже нет в календаре — обмен не состоится.',
  'swap.answered': 'На этот обмен уже ответили.',
  'team.left': 'Этот человек уже вышел из команды.',
  'consent.photo': 'Чтобы прочитать фото, его нужно отправить внешнему сервису, а этот аккаунт на это ещё не согласился. Включается в настройках, в разделе «Приватность».',
  'auth.password.short': PASSWORD_TOO_SHORT,
  'auth.password.long': PASSWORD_TOO_LONG,
};

const wordError = (status: number, body: { message?: string; code?: string | null }, retryAfter: number | null): ApiError => {
  const code = body.code ?? null;

  if (code === 'auth.locked') {
    const minutes = Math.max(1, Math.ceil((retryAfter ?? 900) / 60));

    return new ApiError(
      status,
      `${t('Слишком много попыток. Дверь закрыта, попробуйте через')} ${minutes} ${t('мин')}.`,
      code,
      retryAfter,
    );
  }

  if (code !== null && code in CODED) return new ApiError(status, t(CODED[code]), code, retryAfter);

  // Refused by a limit. Some of them count by the hour, and "a moment" is not
  // what to tell somebody who has fifty minutes to wait.
  if (status === 429) {
    return new ApiError(
      status,
      retryAfter !== null && retryAfter >= 60
        ? `${t('Слишком много запросов. Попробуйте через')} ${Math.ceil(retryAfter / 60)} ${t('мин')}.`
        : t('Слишком много запросов. Подождите немного и попробуйте снова.'),
      code,
      retryAfter,
    );
  }

  return new ApiError(status, body.message ?? `HTTP ${status}`, code, retryAfter);
};

/** A refusal as the error everything here throws. */
const errorOf = async (response: Response): Promise<ApiError> => {
  const retryAfter = Number(response.headers.get('Retry-After')) || null;
  let body: { message?: string; code?: string | null } = {};

  try {
    body = (await response.json()) as { message?: string; code?: string | null };
  } catch {
    // The status alone will have to do.
  }

  return wordError(response.status, body, retryAfter);
};

/**
 * How an attempt to renew the session ended.
 *
 * `later` is an answer that cannot have come from the code that spends the
 * refresh token: a limit asking for a pause, or a proxy or a server that
 * never got as far as reading the request. The token is as good as it was a
 * second ago, so the session stays, and whoever was waiting hears what went
 * wrong — which for a held write means staying in the queue.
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

/** No pause is honoured for longer than this, whatever the header says. */
const LONGEST_PAUSE_SECONDS = 300;

let current: Session | null = null;
let refreshing: Promise<Renewal> | null = null;
let authLost: (() => void) | null = null;

/** Until when the server asked not to be asked again, and what it said then. */
let pause: { until: number; error: unknown } | null = null;

/** The session store hangs its sign-out here; api() cannot import it back. */
export function onAuthLost(callback: () => void): void {
  authLost = callback;
}

export function setSession(session: Session | null): void {
  current = session;

  // A new session, or none: a pause on renewing the old one is beside the point.
  pause = null;
  void sessionStore.save(session);
}

export function getSession(): Session | null {
  return current;
}

async function refresh(): Promise<Renewal> {
  if (current === null) return { outcome: 'ended' };

  // Told to wait, and still waiting: asking again now only gets the same
  // answer and counts against whoever shares this address.
  if (pause !== null) {
    if (Date.now() < pause.until) return { outcome: 'later', error: pause.error };

    pause = null;
  }

  refreshing ??= (async (): Promise<Renewal> => {
    try {
      const response = await fetch(`${API_BASE}/shifter/v1/auth/token/refresh`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ refresh_token: current?.refresh_token }),
      });

      if (response.ok) {
        setSession((await response.json()) as Session);

        return { outcome: 'renewed' };
      }

      if (NEVER_READ.has(response.status)) {
        const error = await errorOf(response);

        if (error.retryAfter !== null) {
          pause = {
            until: Date.now() + Math.min(error.retryAfter, LONGEST_PAUSE_SECONDS) * 1000,
            error,
          };
        }

        return { outcome: 'later', error };
      }

      return { outcome: 'ended' };
    } catch {
      // Nothing came back, or nothing that could be read. The request may
      // have been answered all the same, and the token with it.
      return { outcome: 'ended' };
    } finally {
      refreshing = null;
    }
  })();

  return refreshing;
}

/** The one door to the backend: bearer header, one retry through a refresh. */
export async function api<T>(
  path: string,
  options: { method?: string; body?: unknown } = {},
  retried = false,
): Promise<T> {
  const response = await fetch(`${API_BASE}${path}`, {
    method: options.method ?? (options.body !== undefined ? 'POST' : 'GET'),
    headers: {
      'Content-Type': 'application/json',
      ...(current !== null ? { Authorization: `Bearer ${current.access_token}` } : {}),
    },
    body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
  });

  if (response.status === 401 && !retried && current !== null) {
    const renewal = await refresh();

    if (renewal.outcome === 'renewed') return api<T>(path, options, true);

    // Thrown as it came, so the wait the server named goes with it and a
    // write that ran into this waits in the queue like any other held one.
    if (renewal.outcome === 'later') throw renewal.error;

    // The key is dead — a stale simulator session, a revoked device.
    setSession(null);
    authLost?.();
  }

  if (!response.ok) {
    const retryAfter = Number(response.headers.get('Retry-After')) || null;
    let body: { message?: string; code?: string | null } = {};

    try {
      body = (await response.json()) as { message?: string; code?: string | null };
    } catch {
      // The status alone will have to do.
    }

    throw wordError(response.status, body, retryAfter);
  }

  if (response.status === 204) return undefined as T;

  return (await response.json()) as T;
}

/** The same door for a file. */
export async function upload<T>(path: string, form: FormData, retried = false): Promise<T> {
  const response = await fetch(`${API_BASE}${path}`, {
    method: 'POST',
    headers: current !== null ? { Authorization: `Bearer ${current.access_token}` } : {},
    body: form,
  });

  if (response.status === 401 && !retried && current !== null) {
    const renewal = await refresh();

    if (renewal.outcome === 'renewed') return upload<T>(path, form, true);
    if (renewal.outcome === 'later') throw renewal.error;

    setSession(null);
    authLost?.();
  }

  if (!response.ok) {
    const retryAfter = Number(response.headers.get('Retry-After')) || null;
    let body: { message?: string; code?: string | null } = {};

    try {
      body = (await response.json()) as { message?: string; code?: string | null };
    } catch {
      // The status alone will have to do.
    }

    throw wordError(response.status, body, retryAfter);
  }

  return (await response.json()) as T;
}
