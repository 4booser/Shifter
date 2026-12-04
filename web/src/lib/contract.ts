/**
 * How much of a pasted contract is sent.
 *
 * The server reads the first two hundred thousand characters and takes a
 * request of a fixed size. Anything past either is cut here, before sending:
 * a request the server will not take comes back as an error, while a text cut
 * here comes back as an answer about its beginning, which is what a paste
 * that long has always been given.
 *
 * The phone has the same file: mobile/src/lib/contract.ts. Change both.
 */

/** As many characters as are read. */
export const CONTRACT_CHARACTERS = 200_000;

/**
 * As many bytes as the text may take inside the request. The route takes
 * 450,000; what is left over is for the JSON around the text.
 */
export const CONTRACT_BYTES = 440_000;

/** Bytes one UTF-16 unit takes inside a JSON string once that is UTF-8. */
const onTheWire = (code: number): number => {
  // A quote and a backslash are each written with a backslash before them.
  if (code === 0x22 || code === 0x5c) return 2;

  // A line break or a tab has a two-letter escape; the other control
  // characters are spelt out in six.
  if (code < 0x20) {
    return code === 0x08 || code === 0x09 || code === 0x0a || code === 0x0c || code === 0x0d ? 2 : 6;
  }

  if (code < 0x80) return 1;
  if (code < 0x800) return 2;

  // Half of a pair with no other half beside it is spelt out too.
  if (code >= 0xd800 && code <= 0xdfff) return 6;

  return 3;
};

/** The part of a pasted contract that is sent: all of it, unless it is longer than is read or heavier than is taken. */
export function contractToSend(text: string): string {
  const most = Math.min(text.length, CONTRACT_CHARACTERS);
  let bytes = 0;
  let at = 0;

  while (at < most) {
    const code = text.charCodeAt(at);
    const next = at + 1 < text.length ? text.charCodeAt(at + 1) : 0;

    // Two units that are one character travel as four bytes and are kept or
    // dropped together: half of one is not a character at all.
    const paired = code >= 0xd800 && code <= 0xdbff && next >= 0xdc00 && next <= 0xdfff;
    const size = paired ? 4 : onTheWire(code);
    const step = paired ? 2 : 1;

    if (at + step > most || bytes + size > CONTRACT_BYTES) break;

    bytes += size;
    at += step;
  }

  return at === text.length ? text : text.slice(0, at);
}
