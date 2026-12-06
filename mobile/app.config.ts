import { existsSync } from 'node:fs';
import path from 'node:path';

import type { ConfigContext, ExpoConfig } from 'expo/config';

/**
 * app.json, plus the parts of a release build that only exist in the owner's
 * accounts: the EAS project (pushes and over-the-air updates both name the app
 * by it) and the Firebase file Android needs to get a push token at all.
 *
 * A build for people — the production profile in eas.json — refuses to
 * be made without them, with a sentence saying what is missing, instead of
 * coming out of the build looking fine and quietly never receiving a push. A
 * build on a laptop, a development build and a preview for testers go on
 * without them: the app says on its notifications screen that pushes are not
 * set up in this build. See mobile/README, «Что нужно от владельца».
 */

/**
 * A build for the stores: marked by the production profile in eas.json,
 * whose env is set both where eas-cli reads this file on a laptop and on the
 * build server; EAS_BUILD_PROFILE is the server's own word for the same.
 */
const storeBuild = (env: Record<string, string | undefined>): boolean =>
  env.SHIFTER_STORE_BUILD === '1' || env.EAS_BUILD_PROFILE === 'production';

/** Where the Firebase file is: the EAS file variable on a build server, the file beside this one on a laptop. */
function googleServicesFile(root: string, env: Record<string, string | undefined>): string | undefined {
  const fromEas = env.GOOGLE_SERVICES_JSON;

  if (fromEas !== undefined && fromEas !== '') return fromEas;

  return existsSync(path.join(root, 'google-services.json')) ? './google-services.json' : undefined;
}

/** A public address over https, as the release app checks its own on start (src/lib/client-version.ts). */
const publicHttps = (base: string): boolean =>
  /^https:\/\/[^/]+/i.test(base)
  && !/^https:\/\/(localhost|127\.|10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|0\.0\.0\.0|\[::1\]|[^/]*\.local(:|\/|$))/i.test(base);

/** What a store build would be missing, one sentence each. Empty when nothing is. */
export function releaseProblems(config: ExpoConfig, env: Record<string, string | undefined>, root: string): string[] {
  const problems: string[] = [];
  const projectId = (config.extra?.eas as { projectId?: unknown } | undefined)?.projectId;
  const apiBase = env.EXPO_PUBLIC_API_BASE || (config.extra?.apiBase as string | undefined) || '';

  if (typeof projectId !== 'string' || projectId === '') {
    problems.push(
      'expo.extra.eas.projectId is not set in mobile/app.json. Run `npx eas-cli init` in mobile/ and copy the id it prints into app.json.',
    );
  }

  if (!publicHttps(apiBase)) {
    problems.push(`The API address «${apiBase}» is not a public https address; set EXPO_PUBLIC_API_BASE in eas.json.`);
  }

  // Known for certain only on the build server, which is where an Android
  // build without the file is stopped.
  if (env.EAS_BUILD_PLATFORM === 'android' && googleServicesFile(root, env) === undefined) {
    problems.push(
      'No google-services.json for Android pushes. Upload it as the EAS file variable GOOGLE_SERVICES_JSON (eas env:create --type file).',
    );
  }

  return problems;
}

/**
 * Why a bundle made for release must not be made with this address, or null.
 *
 * A release bundle is also what `eas update` sends to every phone, and it
 * reads mobile/.env.local like any other: a laptop's address left there would
 * put every phone on that version on the «this build cannot work» screen.
 */
export function bundleProblem(env: Record<string, string | undefined>): string | null {
  const base = env.EXPO_PUBLIC_API_BASE;

  if (env.NODE_ENV !== 'production' || base === undefined || base === '' || publicHttps(base)) return null;

  return `EXPO_PUBLIC_API_BASE is «${base}», which a release bundle must not use. Keep a laptop's address in mobile/.env.development.local, which only development reads.`;
}

export default ({ config }: ConfigContext): ExpoConfig => {
  const root = __dirname;
  const expo = config as ExpoConfig;
  const bundle = bundleProblem(process.env);

  if (bundle !== null) throw new Error(bundle);

  if (storeBuild(process.env)) {
    const problems = releaseProblems(expo, process.env, root);

    if (problems.length > 0) {
      throw new Error(`This build cannot go to the stores yet:\n- ${problems.join('\n- ')}`);
    }
  }

  const projectId = (expo.extra?.eas as { projectId?: string } | undefined)?.projectId;
  const firebase = googleServicesFile(root, process.env);

  return {
    ...expo,
    android: {
      ...expo.android,
      ...(firebase !== undefined ? { googleServicesFile: firebase } : {}),
    },
    // Updates come from the EAS project; without one there is nowhere to
    // ask, and the build runs the bundle it was made with.
    updates: projectId
      ? { ...expo.updates, url: `https://u.expo.dev/${projectId}` }
      : { ...expo.updates, enabled: false },
  };
};
