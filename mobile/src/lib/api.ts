import type * as Wire from '@/lib/api-schema';
import { accountOf, AUTH_PATHS } from '@/lib/auth-session';
import { t } from '@/lib/i18n';
import { PASSWORD_TOO_LONG, PASSWORD_TOO_SHORT } from '@/lib/password-words';
import { CLIENT } from '@/lib/build-info';
import { addressFault } from '@/lib/client-version';
import Constants from 'expo-constants';
import { randomUUID } from 'expo-crypto';
import { Platform } from 'react-native';
import * as SecureStore from 'expo-secure-store';

/** The part of the server's AuthResponseDto the phone keeps. */
export type Session = Pick<Wire.AuthResponseDto, 'access_token' | 'refresh_token'>;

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

/**
 * Where the server is. EXPO_PUBLIC_API_BASE wins: set by the EAS profile for
 * a build, and by mobile/.env.local for a laptop's server during development.
 * Then app.json's extra, which is the production site, and the production
 * site once more where even that is missing: a build nobody configured talks
 * to the real server rather than to the phone's own localhost.
 */
export const API_BASE: string =
  process.env.EXPO_PUBLIC_API_BASE
  || (Constants.expoConfig?.extra as { apiBase?: string } | undefined)?.apiBase
  || 'https://shifter.ink';

/**
 * Why this build must not use that address, or null. A release build talks
 * only to a public https address (see addressFault); one built otherwise
 * stops on a screen that says so instead of sending tokens in the clear, or
 * handing out feed and roster links nobody outside this network can open.
 */
export const ADDRESS_FAULT: string | null = addressFault(
  API_BASE,
  typeof __DEV__ !== 'undefined' && __DEV__,
);

const CLIENT_HEADER = 'X-Shifter-Client';

/** Every request to the server says which build it came from, so the server can tell an old build from a new one. */
export const clientHeaders = (): Record<string, string> => ({ [CLIENT_HEADER]: CLIENT });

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
 * The sentences in the reader's language, keyed by the server's codes: every
 * code shared/errors.ts lists, which a test holds this table to. A refusal
 * without a code, or with one newer than this build, reaches the screen as
 * the server wrote it, in English.
 */
export const CODED: Record<string, string> = {
  'auth.invalid': 'Неверный логин или пароль.',
  'auth.code': 'Код не подошёл. Коды меняются каждые 30 секунд.',
  'auth.ticket': 'Окно кода истекло — войдите заново.',
  'auth.current': 'Текущий пароль не подошёл.',
  'auth.reset': 'Ссылка больше не действует — запросите новую.',
  'swap.worked': 'Эта смена уже отработана — обменять её нельзя.',
  'swap.past': 'Этот день уже прошёл — обменять смену нельзя.',
  'swap.gone': 'Этой смены уже нет в календаре — обмен не состоится.',
  'swap.answered': 'На этот обмен уже ответили.',
  'swap.busy': 'Одна из этих смен уже участвует в обмене, который ждёт ответа.',
  'cover.gone': 'Эту смену уже нельзя отдать: её отработали, сняли с календаря или отдали другому.',
  'team.left': 'Этот человек уже вышел из команды.',
  'leave.answered': 'По этой заявке уже есть решение.',
  'leave.past': 'Этот отпуск уже прошёл — его не отменить.',
  'team.changed': 'Пока вы это делали, команда изменилась. Обновите экран и попробуйте ещё раз.',
  'conflict.duplicate': 'В тот же момент это изменили в другом месте. Обновите экран и попробуйте ещё раз.',
  'reader.unavailable': 'Сервис чтения фото сейчас недоступен. Попробуйте через минуту — попытка не потрачена.',
  'consent.photo': 'Чтобы прочитать фото, его нужно отправить внешнему сервису, а этот аккаунт на это ещё не согласился. Включается в настройках, в разделе «Приватность».',
  'auth.password.short': PASSWORD_TOO_SHORT,
  'auth.password.long': PASSWORD_TOO_LONG,
  'currency.format': 'Валюта — это три буквы, например EUR.',
  'currency.unknown': 'Такой валюты нет. Укажите её международный код: UAH, EUR или PLN.',
  'gig.closed': 'Биржа для этого аккаунта закрыта.',
  'server.error': 'Ошибка на сервере. Попробуйте ещё раз чуть позже.',
  'auth.login_taken': 'Такой логин уже занят.',
  // The rest of shared/errors.ts, which the tests hold this table to.
  'request.malformed': 'Сервер не смог прочитать запрос. Обновите экран и попробуйте ещё раз.',
  'request.invalid': 'Сервер не принял запрос. Обновите экран и попробуйте ещё раз.',
  'request.not_found': 'Этого уже нет. Обновите экран.',
  'request.conflict': 'Пока вы это делали, данные изменились. Обновите экран и попробуйте ещё раз.',
  'request.too_large': 'Слишком большой запрос. Уменьшите фото или текст и попробуйте ещё раз.',
  'route.unknown': 'Такого адреса у сервера нет. Обновите приложение.',
  'route.method': 'Сервер так не умеет. Обновите приложение.',
  'rate.limited': 'Слишком много запросов. Подождите немного и попробуйте снова.',
  'auth.required': 'Сессия закончилась. Войдите снова.',
  'auth.forbidden': 'У этого аккаунта нет сюда доступа.',
  'auth.claims': 'Сессия повреждена. Войдите снова.',
  'auth.no_account': 'Такого аккаунта больше нет.',
  'auth.locked': 'Слишком много попыток. Дверь закрыта, попробуйте позже.',
  'auth.empty': 'Введите логин и пароль.',
  'auth.login_length': 'Логин — от 4 до 20 символов.',
  'auth.login_chars': 'В логине могут быть только буквы, цифры и спецсимволы.',
  'auth.login_none': 'Не получилось подобрать свободный логин. Попробуйте ещё раз.',
  'auth.not_saved': 'Не получилось сохранить вход. Попробуйте ещё раз.',
  'auth.refresh': 'Сессия закончилась. Войдите снова.',
  'auth.refresh_empty': 'Сессия потерялась. Войдите снова.',
  'auth.google_empty': 'Google не прислал данные для входа. Попробуйте ещё раз.',
  'auth.google_unverified': 'Не получилось подтвердить вход через Google. Попробуйте ещё раз.',
  'auth.google_off': 'Вход через Google на этом сервере не настроен.',
  'auth.first_name': 'Укажите имя.',
  'auth.two_factor_on': 'Вход с кодом уже включён.',
  'auth.two_factor_off': 'Вход с кодом и так выключен.',
  'auth.two_factor_setup': 'Сначала начните настройку заново.',
  'auth.link_incomplete': 'Ссылка неполная. Откройте её из письма целиком.',
  'range.order': 'Начало периода позже его конца.',
  'range.too_long': 'Слишком большой период за один раз. Возьмите поменьше.',
  'range.outside': 'Эти даты за пределами календаря.',
  'date.format': 'Дата в неверном формате.',
  'time.format': 'Время в неверном формате.',
  'colour.format': 'Цвет в неверном формате.',
  'field.required': 'Заполните обязательные поля.',
  'field.too_long': 'Одно из полей слишком длинное — сократите текст.',
  'money.too_large': 'Сумма — не больше 100 000 000.',
  'location.in_use': 'Это место ещё стоит в сменах.',
  'day.changed': 'Этот день изменили на другом устройстве. Обновите его, сравните обе версии и решите, какую оставить.',
  'day.note_long': 'Заметка — не длиннее 500 символов.',
  'day.tips_negative': 'Чаевые не могут быть меньше нуля.',
  'day.cash_tips': 'Чаевых наличными не может быть больше, чем всего чаевых.',
  'day.deductions_negative': 'Вычеты не могут быть меньше нуля.',
  'days.none': 'Не выбрано ни одного дня.',
  'days.too_many': 'Слишком много дней за один раз.',
  'days.mode': 'Непонятно, добавить смену или убрать.',
  'shift.missing': 'Такой смены уже нет. Обновите экран.',
  'sales.duplicate': 'Одна позиция продаж указана дважды.',
  'sales.missing': 'Некоторых позиций продаж уже нет. Обновите экран.',
  'team.missing': 'Такой команды нет.',
  'team.code_empty': 'Введите код приглашения.',
  'team.code_unknown': 'Команды с таким кодом нет. Проверьте код или попросите новый.',
  'team.code_busy': 'Не получилось выдать код приглашения. Попробуйте ещё раз.',
  'team.full': 'В команде нет свободных мест.',
  'team.queue_full': 'В эту команду и так ждут слишком многие. Попробуйте позже.',
  'team.owner_only': 'Это может только владелец команды.',
  'team.managers_only': 'Впускать людей может только владелец или менеджер.',
  'team.trial_range': 'Испытательный срок должен закончиться в пределах пары лет.',
  'team.request_missing': 'Этой заявки уже нет.',
  'team.request_answered': 'На эту заявку уже ответили.',
  'gig.missing': 'Этой вакансии уже нет.',
  'gig.reported': 'Вы уже жаловались на это.',
  'gig.month_for_freelance': 'Разовая смена не может оплачиваться помесячно.',
  'gig.slots': 'Число мест — от 1 до 20.',
  'gig.status': 'Непонятный статус вакансии.',
  'gig.category': 'Такой профессии на бирже нет.',
  'gig.trades_none': 'Выберите хотя бы одну профессию.',
  'gig.pay_period': 'Выберите, за что платят: за час, за смену или за месяц.',
  'gig.employment': 'Выберите: подработка или постоянная работа.',
  'gig.same_minute': 'Смена не может начаться и закончиться в одну минуту.',
  'gig.pay_negative': 'Оплата не может быть меньше нуля.',
  'gig.percent_range': 'Процент — от 0 до 100.',
  'gig.pay_none': 'Укажите ставку, процент с продаж или и то и другое.',
  'gig.photos_few': 'Нужно хотя бы 3 фото заведения.',
  'gig.photos_many': 'Не больше 6 фото.',
  'gig.photo_format': 'Это фото не получилось прочитать. Добавьте его заново.',
  'gig.photo_heavy': 'Фото слишком тяжёлое. Добавьте его заново или выберите другое.',
  'gig.photo_tiny': 'Фото слишком маленькое — на нём ничего не разглядеть. Выберите другое.',
  'gig.photo_unknown': 'Одного из фото у этой вакансии больше нет. Добавьте его заново.',
  'gig.demo_reply': 'Из демо-аккаунта нельзя откликаться. Зарегистрируйтесь, чтобы откликнуться.',
  'gig.demo_contacts': 'Из демо-аккаунта контакты не открыть. Зарегистрируйтесь, чтобы их увидеть.',
  'gig.not_open': 'Эта вакансия уже не принимает отклики.',
  'gig.own': 'Это ваша собственная вакансия.',
  'gig.answered': 'Вы уже откликнулись на эту вакансию.',
  'gig.not_answered': 'Вы не откликались на эту вакансию.',
  'gig.reply_missing': 'Этого отклика уже нет.',
  'gig.reply_contacts': 'Оставьте телефон или Telegram — заведению нужно как-то с вами связаться.',
  'gig.call_stranger': 'Позвать снова можно только того, кто уже у вас работал.',
  'gig.off_board': 'Этого человека больше нет на бирже.',
  'gig.they_answered': 'Этот человек уже откликнулся на вакансию.',
  'gig.rating': 'Оценка — от одной до пяти звёзд.',
  'gig.review_early': 'Отзыв можно оставить после смены, а не до неё.',
  'gig.review_untaken': 'Отзыв можно оставить только тому, кого вы взяли на смену.',
  'gig.review_venue': 'Работник оставляет отзыв о заведении, которое его наняло.',
  'gig.review_sides': 'Отзывы оставляют только заведение и работник после отработанной смены.',
  'gig.reviewed': 'Вы уже оставили отзыв.',
  'gig.profile_missing': 'Такого профиля нет.',
  'gig.card_missing': 'Этой анкеты уже нет.',
  'gig.card_contacts': 'У включённой анкеты должен быть телефон или Telegram — иначе работодатели до вас не дозвонятся.',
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

  // After the limit, which says how long to wait where the code cannot.
  if (code !== null && code in CODED) return new ApiError(status, t(CODED[code]), code, retryAfter);

  return new ApiError(status, body.message ?? `HTTP ${status}`, code, retryAfter);
};

/**
 * No answer from the server: the network is gone, or the request waited
 * longer than any answer takes. It carries no status on purpose: a held write
 * that met this stays in the queue, where a status would read as a refusal.
 */
export class NoAnswer extends Error {
  constructor(public cause: unknown) {
    super(t('Нет связи с сервером.'));
  }
}

/**
 * How long a request may go unanswered. The phone's own fetch waits for ever
 * on Android, and a half-open connection after a change of network, or a bar's
 * wifi asking for a sign-in page, then holds up the queue and every save
 * behind it until the app is restarted.
 */
export const ANSWER_WAIT_MS = 20_000;

/** A file takes longer to go out on a weak network. */
export const UPLOAD_WAIT_MS = 60_000;

/**
 * Ends the request, the answer's body included, once `ms` have passed. A
 * plain timer rather than AbortSignal.timeout: the same on every runtime the
 * app runs on, the browser build among them.
 */
export const within = (ms: number): { signal: AbortSignal } => {
  const controller = new AbortController();

  setTimeout(() => controller.abort(), ms);

  return { signal: controller.signal };
};

/** An answer read to its end: what the callers here look at in one. */
type Answer = Pick<Response, 'status' | 'ok' | 'headers' | 'json'>;

/** Statuses that carry no body to read. */
const BODILESS = new Set([204, 205, 304]);

/**
 * A fetch that gives up after `ms`, and says so in the reader's language. The
 * body is read under the same clock, since a connection can stall halfway
 * through an answer as well, and the clock stops once it is in.
 */
async function reach(url: string, init: RequestInit, ms: number): Promise<Answer> {
  // Never sent, rather than sent somewhere it should not go: the screen that
  // says why covers the app, and a write that got this far stays queued.
  if (ADDRESS_FAULT !== null) throw new NoAnswer(new Error(`API address refused: ${ADDRESS_FAULT}`));

  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), ms);

  try {
    const response = await fetch(url, {
      ...init,
      headers: { ...(init.headers as Record<string, string> | undefined), ...clientHeaders() },
      signal: controller.signal,
    });
    const text = BODILESS.has(response.status) ? '' : await response.text();

    return {
      status: response.status,
      ok: response.ok,
      headers: response.headers,
      json: async () => JSON.parse(text) as unknown,
    };
  } catch (caught) {
    throw new NoAnswer(caught);
  } finally {
    clearTimeout(timer);
  }
}

/** A refusal as the error everything here throws. */
const errorOf = async (response: Answer): Promise<ApiError> => {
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
 * No answer at all is `later` too, once the same token has been offered a
 * second time straight away. A phone loses the network on the way to the
 * server far more often than on the way back; and where the first one did
 * get through, the server takes the same token offered again under the same
 * attempt as a lost answer, not a stolen token, however late the second offer
 * reaches it, and refuses it without ending anything, which ends the session
 * here and nowhere else.
 *
 * `ended` is everything else: the server saying the token is no good, and
 * every answer that says the server read the request but leaves it unknown
 * whether the token was spent on the way: a 500, a 502, a 504, or a yes that
 * cannot be read. A refresh token works once, and the server reads a spent
 * one offered again later as a stolen one and signs the account out
 * everywhere. Signing out here alone is the smaller loss.
 */
type Renewal =
  | { outcome: 'renewed' }
  | { outcome: 'ended' }
  | { outcome: 'later'; error: unknown }
  // The session the request went out under is no longer the one here: its
  // person signed out, or somebody else signed in, while it was out. Whatever
  // the answer, it is not this session's to end or to renew.
  | { outcome: 'gone' };

/**
 * How long the first offer of a refresh token waits. Short, so that somebody
 * on a dead network is not kept waiting long before the second offer. Both
 * offers name one attempt, by which the server knows the second for the
 * phone asking again whenever it arrives; a server of a build that keeps no
 * attempts forgives a token offered twice only for ten seconds, and this
 * keeps the second offer well inside them where the network allows.
 */
export const RENEW_WAIT_MS = 6_000;

/** Answered before the request reached anything that could spend the token. */
// Not 502: the proxy says that as well when the request did reach the
// server and the answer was lost on the way back, by which time the token
// may have been spent.
const NEVER_READ = new Set([408, 429, 503]);

/** No pause is honoured for longer than this, whatever the header says. */
const LONGEST_PAUSE_SECONDS = 300;

let current: Session | null = null;
/**
 * The attempt the current refresh token is offered under. Kept for as long as
 * the token is: a renewal whose offers both went unanswered leaves the token
 * here, and either of them may have spent it, so the next renewal offers it
 * again under the same attempt rather than one the server never saw.
 */
let named: { token: string; attempt: string } | null = null;

/** The renewal under way, and the session it is renewing. */
let refreshing: { from: Session; renewal: Promise<Renewal> } | null = null;
let authLost: (() => void) | null = null;

/** Until when the server asked not to be asked again, and what it said then. */
let pause: { until: number; error: unknown } | null = null;

/** The session store hangs its sign-out here; api() cannot import it back. */
export function onAuthLost(callback: () => void): void {
  authLost = callback;
}

export function setSession(session: Session | null): Promise<void> {
  current = session;

  // A new session, or none: a pause on renewing the old one is beside the point.
  pause = null;

  return sessionStore.save(session).catch(() => undefined);
}

export function getSession(): Session | null {
  return current;
}

/**
 * Renews the session `used` belongs to: the access token the refused request
 * went out with. Where the session has moved on since, a renewal that finished
 * meanwhile has already done it, and the request only has to go again.
 */
async function refresh(used: string | null): Promise<Renewal> {
  if (current === null) return { outcome: 'ended' };

  // Renewed meanwhile, and the request only has to go again; unless the
  // session here now is somebody else's, whose token must not carry it.
  if (used !== null && current.access_token !== used) {
    return accountOf(current.access_token) === accountOf(used) ? { outcome: 'renewed' } : { outcome: 'gone' };
  }

  // Told to wait, and still waiting: asking again now only gets the same
  // answer and counts against whoever shares this address.
  if (pause !== null) {
    if (Date.now() < pause.until) return { outcome: 'later', error: pause.error };

    pause = null;
  }

  if (refreshing !== null && refreshing.from === current) return refreshing.renewal;

  const from = current;
  const renewal = (async (): Promise<Renewal> => {
    const offered = from.refresh_token;
    // One name for every offer of this token: a token one offer spent,
    // offered again by the next, is this phone asking twice to the server,
    // not somebody else holding the token.
    if (named?.token !== offered) named = { token: offered, attempt: randomUUID() };

    const { attempt } = named;
    const offer = (ms: number) =>
      reach(
        `${API_BASE}${AUTH_PATHS.refresh}`,
        {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ refresh_token: offered, attempt }),
        },
        ms,
      );

    try {
      let response: Answer;

      try {
        response = await offer(RENEW_WAIT_MS);
      } catch {
        try {
          // Once more, at once, while a renewal that did get through is
          // still recent enough for the server to tell the two apart.
          response = await offer(ANSWER_WAIT_MS);
        } catch (error) {
          // Still nothing. The phone is most likely offline, and the token
          // most likely never left it: the session waits for the network.
          return { outcome: 'later', error };
        }
      }

      if (response.ok) {
        const next = (await response.json()) as Session;

        // Signed out, or somebody else signed in, while it was out: the new
        // pair is nobody's here, and the server is asked to end it rather
        // than keep a session alive that no device holds.
        if (current !== from) {
          void reach(
            `${API_BASE}${AUTH_PATHS.logout}`,
            {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ refresh_token: next.refresh_token }),
            },
            ANSWER_WAIT_MS,
          ).catch(() => undefined);

          return { outcome: 'gone' };
        }

        // Kept on the device before anything goes again: the token just
        // offered is spent, and a restart that found it still stored would
        // offer it a second time, which the server reads as a stolen one.
        await setSession(next);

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

      return current === from ? { outcome: 'ended' } : { outcome: 'gone' };
    } catch {
      // A yes that could not be read: the token was spent on the way to it.
      return current === from ? { outcome: 'ended' } : { outcome: 'gone' };
    } finally {
      // Everybody waiting already holds this promise. A request that went out
      // with the old token and comes back refused after this is answered
      // from the session check at the top, not by another renewal.
      if (refreshing?.from === from) refreshing = null;
    }
  })();

  refreshing = { from, renewal };

  return renewal;
}

/** A 429 on a read is asked again once, after the wait the server named, but never after a wait longer than this. */
const LONGEST_RETRY_SECONDS = 10;

/** A refusal that named no wait is asked again after this long. */
const RETRY_WITHOUT_WAIT_SECONDS = 1;

/** The one door to the backend: bearer header, one retry through a refresh, and one more for a read the limit turned away. */
export async function api<T>(
  path: string,
  /** `wait`: how long to wait for an answer, where the usual is too long for the caller. */
  options: { method?: string; body?: unknown; wait?: number } = {},
  retried = false,
  waited = false,
): Promise<T> {
  const used = current?.access_token ?? null;
  const method = options.method ?? (options.body !== undefined ? 'POST' : 'GET');
  const response = await reach(
    `${API_BASE}${path}`,
    {
      method,
      headers: {
        'Content-Type': 'application/json',
        ...(used !== null ? { Authorization: `Bearer ${used}` } : {}),
      },
      body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
    },
    options.wait ?? ANSWER_WAIT_MS,
  );

  if (response.status === 401 && !retried && current !== null) {
    const renewal = await refresh(used);

    if (renewal.outcome === 'renewed') return api<T>(path, options, true, waited);

    // Thrown as it came, so the wait the server named goes with it and a
    // write that ran into this waits in the queue like any other held one.
    if (renewal.outcome === 'later') throw renewal.error;

    // Its session left while it was out; the one here now is not touched.
    if (renewal.outcome === 'gone') throw await errorOf(response);

    // The key is dead — a stale simulator session, a revoked device.
    await setSession(null);
    authLost?.();
  }

  // The limit counts every request an account makes, and a screen that opens
  // with several reads can meet it while somebody is only moving between tabs.
  // A read asks again once, after the wait the server named: the bucket
  // refills every few seconds. A write is never sent twice from here; the
  // outbox holds a refused one for the wait the error carries.
  if (response.status === 429 && method === 'GET' && !waited) {
    const wait = Number(response.headers.get('Retry-After')) || RETRY_WITHOUT_WAIT_SECONDS;

    if (wait <= LONGEST_RETRY_SECONDS) {
      await new Promise((resolve) => setTimeout(resolve, wait * 1000));

      return api<T>(path, options, retried, true);
    }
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
  const used = current?.access_token ?? null;
  const response = await reach(
    `${API_BASE}${path}`,
    {
      method: 'POST',
      headers: used !== null ? { Authorization: `Bearer ${used}` } : {},
      body: form,
    },
    UPLOAD_WAIT_MS,
  );

  if (response.status === 401 && !retried && current !== null) {
    const renewal = await refresh(used);

    if (renewal.outcome === 'renewed') return upload<T>(path, form, true);
    if (renewal.outcome === 'later') throw renewal.error;
    if (renewal.outcome === 'gone') throw await errorOf(response);

    await setSession(null);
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
