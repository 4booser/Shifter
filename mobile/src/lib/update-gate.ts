import { AppState, Platform } from 'react-native';
import { create } from 'zustand';

import { api } from './api';
import { APP_VERSION } from './build-info';
import { ClientPolicy, updateVerdict } from './client-version';

/** No more often than this: the policy changes with a deploy, not by the minute. */
const SPACING_MS = 60 * 60 * 1000;

/** Not the usual wait: nothing on screen waits for this, and a slow answer is no answer. */
const POLICY_WAIT_MS = 8_000;

interface UpdateGate {
  /** `required` covers the app; `available` is mentioned in the settings. */
  verdict: 'required' | 'available' | 'current';
  latest: string | null;
  storeUrl: string | null;
}

export const useUpdateGate = create<UpdateGate>(() => ({ verdict: 'current', latest: null, storeUrl: null }));

let checkedAt = 0;

/**
 * Asks the server what it thinks of this build. No answer leaves the last
 * verdict standing — a phone without a network is not told to update — and
 * the next return to the app asks again.
 */
export async function checkForUpdate(): Promise<void> {
  if (Date.now() - checkedAt < SPACING_MS) return;

  checkedAt = Date.now();

  try {
    const policy = await api<ClientPolicy>('/shifter/v1/client-policy', { wait: POLICY_WAIT_MS });
    const line = Platform.OS === 'ios' ? policy.ios : Platform.OS === 'android' ? policy.android : null;

    useUpdateGate.setState({
      verdict: updateVerdict(policy, Platform.OS, APP_VERSION),
      latest: line?.latest ?? null,
      storeUrl: line?.store_url ?? null,
    });
  } catch {
    checkedAt = 0;
  }
}

/** Asks on start and each time the app comes back to the front, for the app's whole life. */
export function watchForUpdates(): () => void {
  void checkForUpdate();

  const subscription = AppState.addEventListener('change', (state) => {
    if (state === 'active') void checkForUpdate();
  });

  return () => subscription.remove();
}
