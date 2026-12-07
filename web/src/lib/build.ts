/**
 * Which build of the site this is, and how it names itself to the server.
 *
 * The image is built with the commit it comes from: BUILD_REF goes into
 * NEXT_PUBLIC_BUILD before `next build`, which writes it into the bundle. A
 * crash report says it, and so does every request, in the same header the
 * phone sends: the request log then tells a tab still running last week's
 * bundle from the one just shipped, and the site from the phone's old builds,
 * which all used to log as «none» together.
 */

/** The header every request to the server carries. */
export const CLIENT_HEADER = 'X-Shifter-Client';

/** What a full commit hash is cut to: git's own short form. */
const SHORT_SHA = 7;

/** As long as the server keeps a build in a crash report. */
const BUILD_MAX = 40;

/**
 * The build as the server is told it: a commit hash in git's short form,
 * whatever else was given kept to letters, digits and `._+-`, and `dev` for a
 * bundle built without one, which is a laptop's.
 */
export function buildName(raw: string | undefined): string {
  const text = (raw ?? '').trim();

  if (/^[0-9a-f]{40}$/i.test(text)) return text.slice(0, SHORT_SHA).toLowerCase();

  const kept = text.replace(/[^A-Za-z0-9._+-]/g, '').slice(0, BUILD_MAX);

  return kept === '' ? 'dev' : kept;
}

/** Written into the bundle when it is built. */
export const BUILD: string = buildName(process.env.NEXT_PUBLIC_BUILD);

/** X-Shifter-Client for the site: `web/3f2a1bc`, as the phone's is `mobile/1.2.0+14 (ios)`. */
export const clientTag = (build: string): string => `web/${build}`;

export const CLIENT: string = clientTag(BUILD);

/** Every request to the server says which build it came from. Never to anybody else's server: the bank is not told. */
export const clientHeaders = (): Record<string, string> => ({ [CLIENT_HEADER]: CLIENT });
