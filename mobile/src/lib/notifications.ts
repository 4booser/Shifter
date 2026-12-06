import * as Device from 'expo-device';
import * as Notifications from 'expo-notifications';
import { router } from 'expo-router';
import { Platform } from 'react-native';
import { create } from 'zustand';

import { api, ApiError, NoAnswer } from './api';
import { pushProjectId } from './build-info';
import { todayKey } from './calendar';
import { reportProblem } from './diagnostics';
import { t, useLang } from './i18n';
import { installSecret } from './install-secret';
import { writeStartedShift } from './live-finish';
import { notificationRoute } from './notification-route';
import { CalendarDayData, DaysResponse, ShiftTemplate } from './types';
import { useAutoStart } from '../store/autostart';
import { liveFrom, useLive } from '../store/live';

/** Phone notifications, end to end: ask once, hand the address to the server, and open the screen a tap was… */
/** The token this phone registered with in this run, for signing out. */
let registered: string | null = null;

/**
 * Where registering for pushes got to, for the screen that has to say so.
 *
 * Every way it can end is one the person can tell apart: a simulator has no
 * push service at all, a build made without an EAS project cannot ask for a
 * token, notifications can be turned off for the app, and the system or the
 * server can say no. Before, all of those read «not registered — the switches
 * will appear on a real phone», on the real phone, with no way to try again.
 */
export type PushState =
  | { kind: 'idle' }
  | { kind: 'asking' }
  | { kind: 'simulator' }
  | { kind: 'unconfigured' }
  | { kind: 'denied' }
  | { kind: 'failed'; reason: string }
  | { kind: 'registered'; token: string };

export const usePush = create<{ push: PushState }>(() => ({ push: { kind: 'idle' } }));

const settle = (push: PushState): void => usePush.setState({ push });

/** What a failure is called in the report and on the screen: the library's code where it gave one. */
const reasonOf = (caught: unknown): string => {
  if (caught instanceof ApiError) return caught.code ?? `HTTP ${caught.status}`;

  const code = (caught as { code?: unknown } | null)?.code;

  if (typeof code === 'string' && code !== '') return code;

  return caught instanceof Error && caught.message !== '' ? caught.message.slice(0, 120) : 'unknown';
};

/** How long signing out waits to learn the phone's push token. */
const TOKEN_WAIT_MS = 3_000;

/**
 * The phone's push token, for signing out: the one registered in this run,
 * or, where registering failed (the app opened without a network), the one
 * the system holds, as long as notifications were allowed. Without it the
 * server keeps sending this account's reminders to a phone it has left. Never
 * asks for permission, and gives up rather than hold the sign-out.
 */
export async function phoneToken(): Promise<string | null> {
  if (registered !== null) return registered;

  if (!Device.isDevice) return null;

  let timer: ReturnType<typeof setTimeout> | undefined;

  try {
    if (!(await Notifications.getPermissionsAsync()).granted) return null;

    const late = new Promise<null>((resolve) => {
      timer = setTimeout(() => resolve(null), TOKEN_WAIT_MS);
    });

    const projectId = pushProjectId();

    if (projectId === null) return null;

    return await Promise.race([Notifications.getExpoPushTokenAsync({ projectId }).then((token) => token.data), late]);
  } catch {
    return null;
  } finally {
    clearTimeout(timer);
  }
}

/** What a phone is set to be notified about. */
export interface DeviceSettings {
  time_zone: string;
  notify_at: string;
  notify_tomorrow: boolean;
  notify_payday: boolean;
  notify_unclosed: boolean;
}

/** Changes what this phone is notified about, and reads back what it is now. */
export async function deviceSettings(
  token: string,
  change: Partial<Omit<DeviceSettings, 'time_zone'>> = {},
): Promise<DeviceSettings | null> {
  try {
    return await api<DeviceSettings>('/shifter/v1/push/device', {
      method: 'POST',
      body: { token, ...change },
    });
  } catch {
    return null;
  }
}

/**
 * Asks for permission, gets the phone's push token and hands it to the
 * server. Never throws: whatever stops it is kept in usePush for the
 * notifications screen, and a failure nobody chose is reported to the server
 * with the build it happened in. Called again by the screen's «try again».
 */
export async function registerForPush(language: string): Promise<string | null> {
  // A simulator has no push service to register with; on iOS it cannot even
  // ask, so trying only produces a confusing error in the log.
  if (!Device.isDevice) {
    settle({ kind: 'simulator' });

    return null;
  }

  // Without the EAS project the push service cannot name this app, and the
  // library throws on every attempt. That is the build's fault, not the
  // phone's: said once on the screen, and once to the server.
  const projectId = pushProjectId();

  if (projectId === null) {
    if (usePush.getState().push.kind !== 'unconfigured') {
      reportProblem('Push registration skipped: the build has no EAS project id', '/push');
    }

    settle({ kind: 'unconfigured' });

    return null;
  }

  settle({ kind: 'asking' });

  let token: string;

  try {
    const existing = await Notifications.getPermissionsAsync();
    const granted =
      existing.granted || (await Notifications.requestPermissionsAsync()).granted;

    if (!granted) {
      settle({ kind: 'denied' });

      return null;
    }

    if (Platform.OS === 'android') {
      await Notifications.setNotificationChannelAsync('default', {
        name: 'Shifter',
        importance: Notifications.AndroidImportance.DEFAULT,
      });
    }

    token = (await Notifications.getExpoPushTokenAsync({ projectId })).data;
  } catch (caught) {
    // A phone that cannot be registered is not a phone that should crash,
    // but it is one somebody has to hear about.
    const reason = reasonOf(caught);

    reportProblem(`Push registration failed: ${reason}`, '/push');
    settle({ kind: 'failed', reason });

    return null;
  }

  registered = token;

  try {
    await api('/shifter/v1/push/device', {
      method: 'POST',
      body: {
        token,
        platform: Platform.OS,
        language,
        // Where the phone is, so the evening nudge arrives in the evening.
        time_zone: Intl.DateTimeFormat().resolvedOptions().timeZone,
        // What tells the server this is the same phone, should the token
        // already be on an account somebody signed out of here.
        install_secret: await installSecret(),
      },
    });
  } catch (caught) {
    // No network is the ordinary reason and is not worth a report; a server
    // that refused the token is.
    if (!(caught instanceof NoAnswer)) reportProblem(`Push device refused: ${reasonOf(caught)}`, '/push');

    settle({ kind: 'failed', reason: caught instanceof NoAnswer ? 'offline' : reasonOf(caught) });

    return null;
  }

  settle({ kind: 'registered', token });

  // The language was read when registering began; one chosen while the
  // request was on its way would otherwise wait for the next cold start.
  if (useLang.getState().lang !== language) sendLanguage(useLang.getState().lang);

  return token;
}

/**
 * Keeps the server's idea of this phone's language in step with the app's.
 *
 * The server words every push in the language the phone registered with, and
 * registering happens once per sign-in and cold start. Without this, a person
 * who switched to Ukrainian kept getting Russian pushes until the app was
 * next started from scratch. Only the token and the language go: the row is
 * this account's own, and everything else on it stays as it is.
 */
export function followLanguage(): () => void {
  return useLang.subscribe((state, before) => {
    if (state.lang !== before.lang) sendLanguage(state.lang);
  });
}

/**
 * Only for a phone the server already holds: before the registration has gone
 * through, a row made from these two fields would be missing everything else,
 * and a registration still on its way sends the language itself once it lands.
 */
function sendLanguage(language: string): void {
  const push = usePush.getState().push;

  if (push.kind !== 'registered') return;

  void api('/shifter/v1/push/device', { method: 'POST', body: { token: push.token, language } }).catch(() => {
    // Offline or refused: the next registration sends the language anyway.
  });
}

/** The buttons a notification carries. */
async function registerActions(): Promise<void> {
  try {
    await Notifications.setNotificationCategoryAsync('shift', [
      {
        identifier: 'start',
        buttonTitle: t('Начать смену'),
        // Foreground on purpose: starting a shift writes a running clock the person then wants to see, and a button…
        options: { opensAppToForeground: true },
      },
    ]);

    await Notifications.setNotificationCategoryAsync('payday', [
      { identifier: 'record', buttonTitle: t('Записать выплату'), options: { opensAppToForeground: true } },
    ]);
  } catch {
    // Categories are a nicety; a phone that refuses them still gets the
    // notification and the tap.
  }
}

/** Starts today's planned shift, the way the calendar's own button does. */
async function startTodaysShift(): Promise<boolean> {
  const today = todayKey();

  try {
    await useLive.getState().hydrate();

    // The shift can have opened by itself before the button was pressed, and
    // that clock's start is the true one. Nothing starts over a running shift.
    if (useLive.getState().live !== null) return true;

    const [days, templates] = await Promise.all([
      api<DaysResponse>(`/shifter/v1/days?from=${today}&to=${today}`),
      api<ShiftTemplate[]>('/shifter/v1/shifts').catch(() => [] as ShiftTemplate[]),
    ]);

    const day: CalendarDayData | undefined = days.days[0];
    const plan = day?.shifts.find((entry) => !entry.worked && !entry.needs_cover);

    if (plan === undefined) return false;

    const template = templates.find((entry) => entry.id === plan.shift_id);

    const shift = liveFrom(today, plan, template, new Date().toISOString());

    useAutoStart.getState().markFired(shift.shiftId, shift.date);
    useLive.getState().start(shift);
    void writeStartedShift(shift).catch(() => undefined);

    return true;
  } catch {
    return false;
  }
}

/** The taps already acted on in this run, by the notification's identifier. */
const answered = new Set<string>();

/** Wires the three things a notification can do: arrive while the app is open, be tapped from outside it, and… */
export function wireNotificationTaps(): () => void {
  Notifications.setNotificationHandler({
    handleNotification: async () => ({
      shouldShowBanner: true,
      shouldShowList: true,
      shouldPlaySound: false,
      shouldSetBadge: false,
    }),
  });

  const open = (path: unknown) => {
    const route = notificationRoute(path);

    // Not a screen of the app: the tap has opened the app, and that is all.
    if (route === null) return;

    try {
      router.push(route as never);
    } catch {
      // An unknown path simply opens the app, which is what a tap already did.
    }
  };

  void registerActions();

  const handle = (response: Notifications.NotificationResponse) => {
    // The same tap can arrive twice: from the listener, and as the last
    // response read below, when the app was started by it. Once is enough —
    // twice would start a shift twice.
    const id = response.notification.request.identifier;

    if (typeof id === 'string' && id !== '') {
      if (answered.has(id)) return;

      answered.add(id);
    }

    const data = response.notification.request.content.data as { path?: unknown } | null;

    if (response.actionIdentifier === 'start') {
      void startTodaysShift().then((started) => open(started ? '/live' : '/'));

      return;
    }

    if (response.actionIdentifier === 'record') {
      open('/(tabs)/payouts');

      return;
    }

    open(data?.path);
  };

  const subscription = Notifications.addNotificationResponseReceivedListener(handle);

  // A tap that started the app reached the library before anything here was
  // listening, and the listener never hears of it: the system hands it over
  // as the last response instead. Read once, then cleared, so the next start
  // does not open the same screen again.
  try {
    const last = Notifications.getLastNotificationResponse();

    if (last !== null && last !== undefined) {
      Notifications.clearLastNotificationResponse();
      handle(last);
    }
  } catch {
    // Nothing to read is the usual case; a library that cannot say is the same.
  }

  return () => subscription.remove();
}
