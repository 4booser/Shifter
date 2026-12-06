import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { buildSnapshot, nextShift } from '@/lib/widget';

/*
 * The other half of tools/widget-check. The widget decodes in Swift what this
 * app writes in TypeScript, and the two ship separately. The snapshots in
 * tools/widget-check/snapshots are the meeting point: this spec holds what
 * buildSnapshot writes to them, key for key, and the Swift check decodes the
 * very same files (CI, widget.yml). A change to the snapshot on this side
 * fails here until the files are changed, and the changed files then have to
 * pass the widget's decoder.
 */

const SNAPSHOTS = path.resolve(import.meta.dirname, '..', 'tools', 'widget-check', 'snapshots');

const stored = (name: string): unknown => JSON.parse(readFileSync(path.join(SNAPSHOTS, `${name}.json`), 'utf8'));

/** What the app writes into the shared defaults: a JSON string, read back as the widget reads it. */
const written = (snapshot: ReturnType<typeof buildSnapshot>): unknown => JSON.parse(JSON.stringify(snapshot));

const now = new Date('2026-08-29T19:30:00Z');

const worked = {
  now,
  currency: '₴',
  bankHidden: false,
  today: { shift: 'Вечер', start: '18:00', end: '02:00', worked: true, earned: 1840, next: null },
  month: { label: 'август', earned: 42_300, goal: 60_000, days: 17 },
  money: { balance: 8_420, untilPayday: 6, perDay: 1_403 },
};

describe('the snapshot the widget is held to', () => {
  it('is what the app writes with every figure shown', () => {
    expect(written(buildSnapshot({ ...worked, hidden: false }))).toEqual(stored('shown'));
  });

  it('is what the app writes with the amounts hidden', () => {
    expect(written(buildSnapshot({ ...worked, hidden: true }))).toEqual(stored('hidden'));
  });

  it('is what the app writes on a day off, with the next shift ahead', () => {
    const next = nextShift([{ date: '2026-08-31', shifts: [{ name: 'Утро', start_time: '08:00:00' }] }], '2026-08-29');

    expect(
      written(
        buildSnapshot({
          now,
          hidden: false,
          currency: 'zł',
          bankHidden: false,
          today: { shift: null, start: null, end: null, worked: false, earned: null, next },
          month: { label: 'август', earned: 0, goal: null, days: 0 },
          money: null,
        }),
      ),
    ).toEqual(stored('day-off'));
  });
});
