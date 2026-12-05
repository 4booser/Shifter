import { describe, expect, it } from 'vitest';

import { placeIcs } from '@/lib/ics-placing';
import { Draft, marked, standingOn } from '@/lib/photo-rows';
import type { CalendarDayData } from '@/lib/types';

/*
 * A rota read off a photo runs into the month after the one on screen. What
 * stands on its days is asked of the server for the whole stretch, and the
 * shift goes on by the server's own stroke: a day there that already holds
 * something is neither refused nor written over.
 */

const day = (date: string, over: Record<string, unknown> = {}) =>
  ({
    date,
    version: 2,
    shifts: [],
    sales: [],
    tips: null,
    tips_cash: null,
    tip_pool: null,
    deductions: 0,
    note: null,
    colour: null,
    ...over,
  }) as unknown as CalendarDayData;

const row = (date: string): Draft => ({
  date,
  name: 'Д',
  start: null,
  end: null,
  templateId: 7,
  conflict: false,
  kept: false,
});

describe('the rows of a photographed rota', () => {
  it('asks what stands once, across the month the screen is not on', async () => {
    const days = new Map([
      ['2026-12-02', day('2026-12-02', { shifts: [{ shift_id: 3, worked: false }] })],
      ['2026-12-03', day('2026-12-03', { tips: 400 })],
    ]);
    const asked: string[] = [];
    const call = async <T>(path: string): Promise<T> => {
      asked.push(path);

      return { days: [...days.values()] } as T;
    };

    const rows = [row('2026-11-28'), row('2026-12-02'), row('2026-12-03')];
    const standing = await standingOn(call, rows);

    expect(asked).toEqual(['/shifter/v1/days?from=2026-11-28&to=2026-12-03']);

    const shown = rows.map((item) => marked(item, standing!));

    // A shift there: taken. Tips without a shift: shown as holding something,
    // which stays when the shift goes on beside it.
    expect(shown.map((item) => [item.conflict, item.kept])).toEqual([
      [false, false],
      [true, false],
      [false, true],
    ]);
  });

  it('says it could not look, rather than calling every day free', async () => {
    const call = async <T>(): Promise<T> => {
      throw Object.assign(new Error('offline'), { status: 0 });
    };

    expect(await standingOn(call, [row('2026-12-02')])).toBeNull();
  });

  it('puts the shift beside the tips of a day in another month, with no refusal and nothing lost', async () => {
    const days = new Map([['2026-12-03', day('2026-12-03', { version: 0, tips: 400, note: 'обмен', sales: [{ sales_id: 2, quantity: 3 }] })]]);
    const methods: string[] = [];
    const call = async <T>(path: string, options: { method?: string; body?: unknown } = {}): Promise<T> => {
      methods.push(`${options.method ?? 'GET'} ${path}`);

      if (path === '/shifter/v1/days/bulk') {
        const body = options.body as { dates: string[]; shift_id: number };

        return body.dates.map((date) => {
          const held = days.get(date) ?? day(date, { version: 0 });
          const after = { ...held, version: (held.version ?? 0) + 1, shifts: [...held.shifts, { shift_id: body.shift_id }] };

          days.set(date, after as CalendarDayData);

          return { ...after, changed: true };
        }) as T;
      }

      return { days: [...days.values()] } as T;
    };

    const placed = await placeIcs(call, [{ date: '2026-12-03', templateId: 7 }], []);

    // A day built from an empty copy at version 0 used to be refused when a
    // day stood there, or written over when that day was itself at 0.
    expect(placed.shifts).toEqual({ added: 1, already: 0, failed: 0 });
    expect(methods).not.toContain('PUT /shifter/v1/days/2026-12-03');
    expect(days.get('2026-12-03')).toMatchObject({ tips: 400, note: 'обмен', sales: [{ sales_id: 2, quantity: 3 }] });
  });
});
