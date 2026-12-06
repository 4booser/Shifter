/**
 * Which build of the app this is, as the server hears it, and what the
 * server says about it. Pure: the values from the phone come in from
 * build-info.ts, so the rules run under the test runner as they are.
 */

/** What every request to the server carries in X-Shifter-Client: `mobile/1.2.0+14 (ios)`. */
export const clientTag = (version: string, build: string, os: string): string =>
  `mobile/${version}+${build} (${os})`;

/** One platform's line of the server's policy. Any of the three may be unset. */
export interface PlatformPolicy {
  min_supported: string | null;
  latest: string | null;
  store_url: string | null;
}

/** GET /shifter/v1/client-policy. */
export interface ClientPolicy {
  ios: PlatformPolicy;
  android: PlatformPolicy;
}

/** A version as the stores number them, as numbers, or null for anything else. */
const parts = (version: string | null | undefined): number[] | null => {
  const text = version?.trim() ?? '';

  return /^\d{1,4}(\.\d{1,4}){0,2}$/.test(text) ? text.split('.').map(Number) : null;
};

/**
 * Below zero when `a` is older than `b`, above when newer, zero when the same;
 * null when either is not a version, so that nothing is decided on a guess.
 * A missing part is a zero: 1.2 is 1.2.0.
 */
export function compareVersions(a: string | null | undefined, b: string | null | undefined): number | null {
  const left = parts(a);
  const right = parts(b);

  if (left === null || right === null) return null;

  for (let i = 0; i < 3; i += 1) {
    const difference = (left[i] ?? 0) - (right[i] ?? 0);

    if (difference !== 0) return Math.sign(difference);
  }

  return 0;
}

/**
 * What the policy means for this build. `required`: nothing but «update»
 * until it is. `available`: a newer one is out, which the settings mention.
 * Anything the phone cannot read — no policy, another platform, a version
 * that is not one — is `current`: a gate is only shut on a clear answer.
 */
export function updateVerdict(
  policy: ClientPolicy | null,
  os: string,
  version: string,
): 'required' | 'available' | 'current' {
  const line = os === 'ios' ? policy?.ios : os === 'android' ? policy?.android : undefined;

  if (line === undefined || line === null) return 'current';

  if ((compareVersions(version, line.min_supported) ?? 0) < 0) return 'required';

  if ((compareVersions(version, line.latest) ?? 0) < 0) return 'available';

  return 'current';
}

/** Addresses no phone outside this one's network can reach. */
const LOCAL_HOST =
  /^(localhost|127\.\d+\.\d+\.\d+|10\.\d+\.\d+\.\d+|192\.168\.\d+\.\d+|172\.(1[6-9]|2\d|3[01])\.\d+\.\d+|0\.0\.0\.0|\[::1\]|.*\.local)$/i;

/**
 * Why a release build must not talk to this address, or null when it may.
 *
 * The address is where every request and its token go, and the base of the
 * links the app hands out — the calendar feed, the public roster — so a
 * release takes only a public address over https. A development build takes
 * anything: a laptop on the same wifi is what it is for.
 */
export function addressFault(base: string, development: boolean): string | null {
  if (development) return null;

  let url: URL;

  try {
    url = new URL(base);
  } catch {
    return 'not an address';
  }

  if (url.protocol !== 'https:') return 'not https';

  if (LOCAL_HOST.test(url.hostname)) return 'not public';

  return null;
}
