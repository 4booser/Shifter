import * as Application from 'expo-application';
import Constants from 'expo-constants';
import { Platform } from 'react-native';

import { clientTag } from './client-version';

/**
 * What this build is, read from the phone itself. The store version and
 * build number come from the native app rather than app.json: EAS numbers
 * the builds remotely, so app.json never holds the build number at all.
 */
export const APP_VERSION: string =
  Application.nativeApplicationVersion ?? Constants.expoConfig?.version ?? '0.0.0';

export const APP_BUILD: string = Application.nativeBuildVersion ?? '0';

/** X-Shifter-Client, sent with every request to the server. */
export const CLIENT: string = clientTag(APP_VERSION, APP_BUILD, Platform.OS);

/**
 * The EAS project the push service knows this app by, or null where the
 * build was made without one (see «Что нужно от владельца» in mobile/README).
 * Without it there is no push token to ask for.
 */
export function pushProjectId(): string | null {
  const fromConfig = (Constants.expoConfig?.extra as { eas?: { projectId?: unknown } } | undefined)?.eas?.projectId;
  const id = typeof fromConfig === 'string' && fromConfig !== '' ? fromConfig : Constants.easConfig?.projectId;

  return typeof id === 'string' && id !== '' ? id : null;
}
