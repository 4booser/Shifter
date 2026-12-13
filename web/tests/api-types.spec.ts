import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';

import { describe, expect, it } from 'vitest';

/*
 * What the server answers is named once, in shared/api/schema.ts, generated
 * from the server's own description of itself. A client that writes the
 * answer's shape out at the call — api<{ token: string }>(…) — keeps a copy
 * the server's next change does not reach: a field renamed there still reads
 * as present here, and nothing fails until somebody opens the screen. The
 * web and the phone name a type from the schema, or one built on it.
 */

const root = join(__dirname, '..', '..');

/** A client call handed the shape of its answer written out in braces. */
const INLINE = /\b(api|call|upload|postPhoto)\s*<\s*(\{|Array<\s*\{)/g;

function sources(dir: string): string[] {
  return readdirSync(dir, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile() && /\.tsx?$/.test(entry.name) && !entry.parentPath.includes('node_modules'))
    .map((entry) => join(entry.parentPath, entry.name));
}

describe('the answers the clients read', () => {
  it('are named types, not shapes written at the call', () => {
    const inline: string[] = [];

    for (const dir of ['web/src', 'mobile/src']) {
      for (const file of sources(join(root, dir))) {
        const text = readFileSync(file, 'utf8');

        for (const match of text.matchAll(INLINE)) {
          inline.push(`${relative(root, file)}:${text.slice(0, match.index).split('\n').length}`);
        }
      }
    }

    expect(inline).toEqual([]);
  });

  it('finds a shape written at the call', () => {
    const found = (text: string) => [...text.matchAll(INLINE)].length;

    expect(found('await api<{ token: string }>(`/shifter/v1/calendar/feed`)')).toBe(1);
    expect(found('call<Array<{ id: number }>>(path)')).toBe(1);
    expect(found('api<Wire.FeedTokenDto>(path)')).toBe(0);
    expect(found('api<Wire.GigDto[]>(path)')).toBe(0);
  });
});
