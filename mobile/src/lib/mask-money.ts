/**
 * Sums written into sentences, shuttered the way the formatters shutter a
 * figure. The daily brief arrives from the server as finished text with the
 * money already in it («До цели 32 000 ₴ осталось 28 774 ₴»), so the eye
 * cannot reach it through money() and has to find the sums in the words.
 *
 * Mirrors web/src/lib/settings/mask.ts, line for line.
 */

// A figure with its hryvnia mark on either side: digits grouped by plain,
// no-break or narrow spaces, an optional fraction, and a minus of either kind.
// A space counts only between digits, so the one after a figure stays put.
const FIGURE = String.raw`[−-]?\d+(?:[ \u00a0\u202f]\d+)*(?:[.,]\d+)?`;
const SUM = new RegExp(String.raw`${FIGURE}[ \u00a0\u202f]?₴|₴[ \u00a0\u202f]?${FIGURE}`, 'g');

export const SHUT = '₴•••';

/** The text with every sum in it replaced by the shutter. */
export function maskMoney(text: string): string {
  return text.replace(SUM, SHUT);
}

/** Only where the eye is shut. */
export function maskIf(shut: boolean, text: string): string;
export function maskIf(shut: boolean, text: string | null): string | null;
export function maskIf(shut: boolean, text: string | null): string | null {
  return shut && text !== null ? maskMoney(text) : text;
}

/**
 * Whether the brief's paragraph and tip can be shown at all. Words the outside
 * model chose may carry a sum in any shape («три тысячи», «3k»), which no
 * pattern catches, so with the eye shut they are not shown; ours are written
 * one known way and are shown masked.
 */
export function briefWordsShown(shut: boolean, source: string): boolean {
  return !shut || source !== 'model';
}
