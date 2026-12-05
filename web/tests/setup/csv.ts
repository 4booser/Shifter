/**
 * A CSV read back into cells, for the tests that check what the app writes out.
 * The app itself reads no spreadsheet: a table goes to the server's import,
 * which reads CSV and Excel files alike.
 */

/** Splits on the delimiter the file actually uses and honours quoting, so a note containing a comma does not… */
export function parseCsv(text: string): string[][] {
  const clean = text.replace(/^﻿/, '');
  const delimiter = pickDelimiter(clean);

  const rows: string[][] = [];
  let row: string[] = [];
  let value = '';
  let quoted = false;

  for (let index = 0; index < clean.length; index += 1) {
    const char = clean[index];

    if (quoted) {
      if (char === '"') {
        // A doubled quote inside a quoted value is one literal quote.
        if (clean[index + 1] === '"') {
          value += '"';
          index += 1;
        } else {
          quoted = false;
        }
      } else {
        value += char;
      }

      continue;
    }

    if (char === '"') {
      quoted = true;
    } else if (char === delimiter) {
      row.push(value);
      value = '';
    } else if (char === '\n') {
      row.push(value);
      rows.push(row);
      row = [];
      value = '';
    } else if (char !== '\r') {
      value += char;
    }
  }

  if (value.length > 0 || row.length > 0) {
    row.push(value);
    rows.push(row);
  }

  return rows.filter((entry) => entry.some((cell) => cell.trim().length > 0));
}

/** Whichever separator appears most on the first line wins. */
function pickDelimiter(text: string): string {
  const first = text.slice(0, text.indexOf('\n') + 1 || undefined);
  const counts = [',', ';', '\t'].map((sign) => ({
    sign,
    count: first.split(sign).length - 1,
  }));

  return counts.sort((a, b) => b.count - a.count)[0].count > 0
    ? counts.sort((a, b) => b.count - a.count)[0].sign
    : ',';
}
