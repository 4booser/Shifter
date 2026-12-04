/**
 * Sums written into sentences, shuttered the way the formatters shutter a
 * figure. The daily brief arrives from the server as finished text with the
 * money already in it («До цели 32 000 ₴ осталось 28 774 ₴»), so the eye
 * cannot reach it through useMoney and has to find the sums in the words.
 *
 * Mirrored in mobile/src/lib/mask-money.ts.
 */

// A figure with its mark on either side: digits grouped by plain, no-break or
// narrow spaces, an optional fraction, and a minus of either kind. A space
// counts only between digits, so the one after a figure stays put. The marks
// are the hryvnia's, the person's own where the brief was written in it, and
// the ISO code the server puts behind a sum in any other currency.
const SPACE = String.raw`[ \u00a0\u202f]`;
const FIGURE = String.raw`[−-]?\d+(?:${SPACE}\d+)*(?:[.,]\d+)?`;
const CODE = String.raw`[A-Z]{3}(?![A-Za-z])`;

const escaped = (mark: string) => mark.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

const sums = (mark: string | undefined): RegExp => {
  // A three-letter mark too: written before the figure («USD1 234») it is the
  // person's own sign, not a code after a sum, and only this catches it.
  const marks = ['₴', ...(mark && mark !== '₴' ? [escaped(mark)] : [])].join('|');

  return new RegExp(
    String.raw`${FIGURE}${SPACE}(${CODE})|${FIGURE}${SPACE}?(?:${marks})|(?:${marks})${SPACE}?${FIGURE}`,
    'g',
  );
};

export const SHUT = '₴•••';

/** The text with every sum in it replaced by the shutter: «••• PLN» for a sum in a currency of its own. */
export function maskMoney(text: string, mark?: string): string {
  return text.replace(sums(mark), (found: string, code: string | undefined) => {
    if (code !== undefined) return `••• ${code}`;

    return mark && !found.includes('₴') ? `${mark}•••` : SHUT;
  });
}

/** Only where the eye is shut. */
export function maskIf(shut: boolean, text: string, mark?: string): string;
export function maskIf(shut: boolean, text: string | null, mark?: string): string | null;
export function maskIf(shut: boolean, text: string | null, mark?: string): string | null {
  return shut && text !== null ? maskMoney(text, mark) : text;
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
