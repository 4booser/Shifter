import { getRandomBytes } from 'expo-crypto';
import * as SecureStore from 'expo-secure-store';
import { Platform } from 'react-native';

/*
 * A secret this installation makes once and keeps, sent with the push token.
 * The server moves a token from one account to another only when the same
 * secret comes with it, which is somebody else signing in on this very phone.
 * It belongs to the installation rather than to a person, so signing out
 * leaves it where it is, and it is kept on this device only: a backup brought
 * to a new phone is a new installation there.
 */

const KEY = 'shifter.install-secret';

let kept: Promise<string | null> | null = null;

/** 32 random bytes, as 64 hex characters. */
export function freshSecret(): string {
  return Array.from(getRandomBytes(32), (byte) => byte.toString(16).padStart(2, '0')).join('');
}

async function read(): Promise<string | null> {
  if (Platform.OS === 'web') return globalThis.localStorage?.getItem(KEY) ?? null;

  return SecureStore.getItemAsync(KEY);
}

async function write(secret: string): Promise<void> {
  if (Platform.OS === 'web') {
    globalThis.localStorage?.setItem(KEY, secret);

    return;
  }

  await SecureStore.setItemAsync(KEY, secret, {
    keychainAccessible: SecureStore.AFTER_FIRST_UNLOCK_THIS_DEVICE_ONLY,
  });
}

/**
 * This installation's secret, made the first time it is asked for. Null where
 * the store will not keep one: the token then goes without it, which the
 * server reads as an app from before secrets, and the next launch tries again.
 */
export function installSecret(): Promise<string | null> {
  kept ??= (async () => {
    try {
      const found = await read();

      if (found) return found;

      const made = freshSecret();

      await write(made);

      // Read back, so a store that took the write and kept nothing is not
      // mistaken for one that holds the secret this phone will send again.
      return (await read()) === made ? made : null;
    } catch {
      return null;
    }
  })().then((secret) => {
    if (secret === null) kept = null;

    return secret;
  });

  return kept;
}
