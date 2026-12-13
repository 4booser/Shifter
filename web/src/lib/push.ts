'use client';

import type * as Wire from '@/lib/api/schema';

import { HttpError, api } from './api/http';
import { Settings } from './settings/settings';

/** The browser half of web push. */

const API = '/shifter/v1/push';

/** 'refused' is the server turning this browser's subscription down: notifications will not come here, and the person is told so. */
export type PushState = 'unsupported' | 'denied' | 'off' | 'on' | 'refused';

export function pushSupported(): boolean {
  return 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;
}

function wantsPush(settings: Settings): boolean {
  return (
    settings.notifyTomorrow
    || settings.notifyUnclosed
    || settings.notifyPayday
    || settings.notifyDigest
    || settings.notifyOvertime
  );
}

/** The applicationServerKey format PushManager insists on. */
function toKeyBytes(base64url: string): Uint8Array {
  const padded = base64url + '='.repeat((4 - (base64url.length % 4)) % 4);
  const raw = atob(padded.replace(/-/g, '+').replace(/_/g, '/'));

  return Uint8Array.from(raw, (char) => char.charCodeAt(0));
}

async function currentSubscription(): Promise<PushSubscription | null> {
  const registration = await navigator.serviceWorker.getRegistration();

  return (await registration?.pushManager.getSubscription()) ?? null;
}

export async function pushState(settings: Settings): Promise<PushState> {
  if (!pushSupported()) return 'unsupported';
  if (Notification.permission === 'denied') return 'denied';
  if (!wantsPush(settings)) return 'off';

  return (await currentSubscription()) !== null ? 'on' : 'off';
}

/** Turns notifications on (or updates the stored preferences). */
export async function syncPush(settings: Settings): Promise<PushState> {
  if (!pushSupported()) return 'unsupported';

  if (!wantsPush(settings)) {
    await disablePush();

    return 'off';
  }

  const permission = await Notification.requestPermission();

  if (permission !== 'granted') return 'denied';

  const { key } = await api<Wire.PushKeyDto>(`${API}/public-key`);
  const registration = await navigator.serviceWorker.register('/sw.js');

  await navigator.serviceWorker.ready;

  let subscription = await registration.pushManager.getSubscription();

  if (subscription === null) {
    subscription = await registration.pushManager.subscribe({
      userVisibleOnly: true,
      applicationServerKey: toKeyBytes(key) as BufferSource,
    });
  }

  return store(subscription, settings);
}

/** Hands the server this browser's subscription. A refusal comes back as a state to show, not as an error nobody catches. */
async function store(subscription: PushSubscription, settings: Settings): Promise<PushState> {
  const json = subscription.toJSON();

  try {
    await api(`${API}/subscription`, {
      method: 'PUT',
      body: {
        endpoint: subscription.endpoint,
        p256dh: json.keys?.['p256dh'] ?? '',
        auth: json.keys?.['auth'] ?? '',
        time_zone: Intl.DateTimeFormat().resolvedOptions().timeZone,
        language: settings.language,
        notify_tomorrow: settings.notifyTomorrow,
        notify_unclosed: settings.notifyUnclosed,
        notify_payday: settings.notifyPayday,
        notify_digest: settings.notifyDigest,
        notify_overtime: settings.notifyOvertime,
        notify_at: settings.notifyAt,
      },
    });
  } catch (caught) {
    if (caught instanceof HttpError && caught.status === 400) {
      note(REFUSED, subscription.endpoint);

      return 'refused';
    }

    throw caught;
  }

  note(REFUSED, null);

  return 'on';
}

/** The address of the subscription the server last refused, so a start does not ask again and again for the same no. */
const REFUSED = 'shifter.push.refused';

/** Set while a subscription is being renewed: the old one given up, the new one not yet with the server. */
const RENEWING = 'shifter.push.renewing';

/** Storage that may refuse, as in a private window: then nothing is remembered and nothing breaks. */
function noted(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function note(key: string, value: string | null): void {
  try {
    if (value === null) localStorage.removeItem(key);
    else localStorage.setItem(key, value);
  } catch {
    // Remembered for this start only, which is enough.
  }
}

/** Whether a refusal has already been said on this browser, so the shell does not say it at every start. */
export function pushRefusalKnown(): boolean {
  return noted(REFUSED) !== null;
}

/**
 * A new subscription in place of one the server forgot. The key is fetched
 * before anything is given up, and the renewal is noted until the server
 * has the new one, so a network lost half way is finished on the next start
 * rather than leaving the browser with nothing.
 */
async function renew(
  registration: ServiceWorkerRegistration,
  settings: Settings,
  held: PushSubscription | null,
): Promise<PushState> {
  const { key } = await api<Wire.PushKeyDto>(`${API}/public-key`);

  note(RENEWING, '1');
  await held?.unsubscribe();

  const fresh = await registration.pushManager.subscribe({
    userVisibleOnly: true,
    applicationServerKey: toKeyBytes(key) as BufferSource,
  });
  const state = await store(fresh, settings);

  note(RENEWING, null);

  return state;
}

/**
 * Asked when the app starts: does the server still send to this browser?
 *
 * The server drops a subscription the push service no longer knows, or one
 * that fails its rule, and the browser goes on holding it, so the settings
 * said «subscribed» while nothing arrived. When the server has forgotten it,
 * the browser gives it up and subscribes again: a push service that forgot
 * an address does not take it back, so it has to be a new one. Silent, since
 * the person agreed to notifications already; only a refusal is said.
 *
 * Only a browser that holds a subscription is looked at, or one whose
 * renewal was cut short. One without any was never subscribed here, or was
 * unsubscribed on sign-out, and is subscribed from the settings, where the
 * person asks for it.
 */
export async function keepPush(settings: Settings): Promise<PushState> {
  if (!pushSupported()) return 'unsupported';
  if (Notification.permission === 'denied') return 'denied';
  if (Notification.permission !== 'granted' || !wantsPush(settings)) return 'off';

  const registration = await navigator.serviceWorker.getRegistration();

  if (registration === undefined) return 'off';

  const held = await registration.pushManager.getSubscription();

  // Nothing held, unless a renewal was cut short after the old one went.
  if (held === null) return noted(RENEWING) === null ? 'off' : renew(registration, settings, null);

  // Refused before, by this very address: said already, not asked again.
  // Changing a setting sends it again, and a server that takes it then
  // clears this.
  if (noted(REFUSED) === held.endpoint) return 'refused';

  let kept: boolean;

  try {
    ({ kept } = await api<Wire.PushCheckAnswer>(`${API}/subscription/check`, {
      method: 'POST',
      body: { endpoint: held.endpoint },
    }));
  } catch (caught) {
    // A server with notifications switched off sends nobody anything.
    if (caught instanceof HttpError && caught.status === 404) return 'off';

    throw caught;
  }

  return kept ? 'on' : renew(registration, settings, held);
}

/** Both toggles off: the device stops existing as far as the server knows. */
export async function disablePush(): Promise<void> {
  const subscription = await currentSubscription();

  if (subscription === null) return;

  try {
    await api(`${API}/subscription`, {
      method: 'DELETE',
      body: { endpoint: subscription.endpoint },
    });
  } catch {
    // The server row is cleaned up by the dead-endpoint sweep either way.
  }

  await subscription.unsubscribe();
}

/** Fires a real notification at this account's devices, for the settings UI. */
export async function testPush(): Promise<void> {
  await api(`${API}/test`, { method: 'POST' });
}
