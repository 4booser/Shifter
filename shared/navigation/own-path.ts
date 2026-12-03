/*
 * Where the app goes when it was handed the address rather than wrote it: the
 * page to come back to after signing in on the web, the screen a notification
 * names on the phone. One rule for both — a path of the app's own.
 *
 * Held to the cases in shared/navigation/own-path.cases.json, which both test
 * suites run.
 */

/** A backslash, which a browser reads as a slash, or one of the characters it drops from an address before reading it. */
const hasWhatNoPathHolds = (text: string): boolean => {
  for (let index = 0; index < text.length; index++) {
    const unit = text.charCodeAt(index);

    if (unit === 0x5c || unit < 0x20 || unit === 0x7f) return true;
  }

  return false;
};

/** The part of an address that names a place: what comes before the query and the fragment. */
const placeOf = (address: string): string => address.split(/[?#]/, 1)[0];

/**
 * From the root of the app, one name after another.
 *
 * A step with no name would put two slashes side by side, and two slashes at
 * the start name another site. A step of one dot or two is a step back, and
 * taking it can leave two slashes at the start where there were none. So a
 * path of the app's own has neither; only its last step may be empty, which
 * is a path that ends in a slash.
 */
const isOwn = (address: string): boolean => {
  if (!address.startsWith('/') || hasWhatNoPathHolds(address)) return false;

  const steps = placeOf(address).split('/').slice(1);

  return steps.every(
    (step, index) => step !== '.' && step !== '..' && (step !== '' || index === steps.length - 1),
  );
};

/** What the percent-escapes in a text stand for, byte by byte. Never throws, whatever the text. */
const unescaped = (text: string): string =>
  text.replace(/%([0-9a-fA-F]{2})/g, (_, hex: string) => String.fromCharCode(parseInt(hex, 16)));

/**
 * The path itself when it is one of the app's own, and null when it is
 * anything else.
 *
 * The same is asked of what its escapes stand for, however deep they are
 * folded, so that no later reading of the address can find another one
 * inside it.
 */
export function ownPath(target: unknown): string | null {
  if (typeof target !== 'string') return null;

  let seen = target;

  // Each round that changes anything makes the text shorter, so this ends.
  while (isOwn(seen)) {
    const plain = unescaped(seen);

    if (plain === seen) return target;

    seen = plain;
  }

  return null;
}
