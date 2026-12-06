import { Platform } from 'react-native';

import { api } from './api';
import { APP_BUILD, APP_VERSION } from './build-info';

/** The build as the server's report keeps it: letters, digits, dots and dashes only. */
const BUILD = `mobile-${APP_VERSION}-${APP_BUILD}-${Platform.OS}`;

/**
 * Tells the server something went wrong on this phone that nobody would
 * otherwise hear of: the same report the site sends for a page that broke,
 * written to the server's log with the build it came from. Never throws and
 * never waits for an answer; a report that does not get through is lost.
 */
export function reportProblem(message: string, where: string): void {
  void api('/shifter/v1/status/client-error', {
    method: 'POST',
    body: { message, path: where, build: BUILD },
  }).catch(() => undefined);
}
