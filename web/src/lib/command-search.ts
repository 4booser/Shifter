/*
 * How the command palette finds a command for what was typed: a loose match
 * on its name, and a match from the start of a word on its other words.
 */

export interface Command {
  id: string;
  icon: string;
  label: string;
  hint?: string;
  /** Other words somebody might type for it, in the reader's language. */
  keywords?: string;
  run: () => void;
}

export function score(query: string, label: string): number | null {
  const hay = label.toLowerCase();
  const needle = query.toLowerCase();

  if (needle.length === 0) return 0;

  let at = -1;
  let gaps = 0;

  for (const char of needle) {
    const next = hay.indexOf(char, at + 1);

    if (next === -1) return null;

    if (at !== -1) gaps += next - at - 1;
    at = next;
  }

  // Earlier and tighter matches beat scattered ones.
  return gaps * 2 + hay.indexOf(needle[0]);
}

/** A command's rank: by its name first, and by its other words behind every match on a name. */
export function rank(query: string, command: Command): number | null {
  const byLabel = score(query, command.label);

  if (byLabel !== null || command.keywords === undefined) return byLabel;

  // Word by word and from the start of a word: across a whole list of words
  // a scattered match would find nearly anything.
  const words = command.keywords.toLowerCase().split(/[\s,·]+/);
  const needle = query.toLowerCase().trim();

  return needle !== '' && words.some((word) => word.startsWith(needle)) ? 1000 : null;
}
