import * as Device from 'expo-device';
import * as Notifications from 'expo-notifications';
import { router } from 'expo-router';
import { Platform } from 'react-native';

import { api } from './api';
import { todayKey } from './calendar';
import { t } from './i18n';
import { installSecret } from './install-secret';
import { writeStartedShift } from './live-finish';
import { notificationRoute } from './notification-route';
import { CalendarDayData, DaysResponse, ShiftTemplate } from './types';
import { useAutoStart } from '../store/autostart';
import { liveFrom, useLive } from '../store/live';

/** Phone notifications, end to end: ask once, hand the address to the server, and open the screen a tap was… */
/** The token this phone registered with, for the screen that lets somebody change what it is notified about. */
let registered: string | null = null;

export const deviceToken = (): string | null => registered;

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

    return await Promise.race([Notifications.getExpoPushTokenAsync().then((token) => token.data), late]);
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

export async function registerForPush(language: string): Promise<string | null> {
  // A simulator has no push service to register with; on iOS it cannot even
  // ask, so trying only produces a confusing error in the log.
  if (!Device.isDevice) return null;

  const existing = await Notifications.getPermissionsAsync();
  const granted =
    existing.granted || (await Notifications.requestPermissionsAsync()).granted;

  if (!granted) return null;

  if (Platform.OS === 'android') {
    await Notifications.setNotificationChannelAsync('default', {
      name: 'Shifter',
      importance: Notifications.AndroidImportance.DEFAULT,
    });
  }

  try {
    const token = (await Notifications.getExpoPushTokenAsync()).data;

    registered = token;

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

    return token;
  } catch {
    // A phone that cannot be registered is not a phone that should crash.
    return null;
  }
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

  const subscription = Notifications.addNotificationResponseReceivedListener((response) => {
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
  });

  return () => subscription.remove();
}
