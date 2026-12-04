import { describe, expect, it } from 'vitest';

import { CalendarDayData } from '@/lib/calendar/models';
import { daysToCsv } from '@/lib/calendar/csv-export';
import { parseCsv } from '@/lib/export/import';

/** The file people press «выгрузить» on and open in a spreadsheet. */
function day(note: string): CalendarDayData {
  return {
    date: '2026-09-01',
    shifts: [],
    sales: [],
    tips: null,
    tips_cash: null,
    tip_pool: null,
    tip_out: 0,
    deductions: 0,
    note,
    colour: null,
    below_floor: false,
    hours: 0,
    earned: 0,
    planned: 0,
  };
}

describe('daysToCsv', () => {
  it("puts the overtime and the share of a wage beside the day's own money", () => {
    const rows = parseCsv(daysToCsv([{ ...day(''), earned: 1_200, overtime: 150, salary: 1_000 }]));
    const at = (name: string) => rows[1][rows[0].indexOf(name)];

    // The three add up to what the calendar says the day brought.
    expect([at('earned'), at('overtime'), at('salary')]).toEqual(['1200', '150', '1000']);
  });

  it('writes no part for a day the server sent without one', () => {
    const rows = parseCsv(daysToCsv([{ ...day(''), earned: 800, overtime: null, salary: null }]));

    expect(rows[1][rows[0].indexOf('salary')]).toBe('0');
  });

  it('does not hand a spreadsheet a formula to run', () => {
    const csv = daysToCsv([day('=1+1')]);
    const rows = parseCsv(csv);

    expect(rows[1].at(-1)).toBe("'=1+1");
  });

  it('keeps an apostrophe the person wrote in front of a formula: the way back in takes one off', () => {
    const csv = daysToCsv([day("'=1+1")]);
    const rows = parseCsv(csv);

    expect(rows[1].at(-1)).toBe("''=1+1");
  });

  it('leaves an ordinary note exactly as it was written', () => {
    const csv = daysToCsv([day('Двойная смена, устал')]);
    const rows = parseCsv(csv);

    expect(rows[1].at(-1)).toBe('Двойная смена, устал');
  });
});
