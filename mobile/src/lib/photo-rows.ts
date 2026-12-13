import type * as Wire from '@/lib/api-schema';

import { CalendarDayData, DaysResponse } from './types';

/** The app's one door to the backend, handed in so that these rules run without a phone under them. */
type Call = <T>(path: string, options?: { method?: string; body?: unknown }) => Promise<T>;

/**
 * One line of a rota read off a photo, as the server hands it over
 * (ParsedShiftDto). Start and end are "HH:mm", or null where the sheet gave a
 * code without hours: the person says which shift it is.
 */
export interface ParsedRow extends Omit<Wire.ParsedShiftDto, 'outside'> {
  /** Not in the month asked about, but in a week at its edge. An older server does not say. */
  outside?: Wire.ParsedShiftDto['outside'];
}

/** What the server read off a photographed rota. */
export interface ScheduleRead extends Omit<Wire.ScheduleReadDto, 'days'> {
  days: ParsedRow[];
}

export interface Draft extends ParsedRow {
  /** Which template this row will be written as; null means "skip it". */
  templateId: number | null;
  /** The day has a shift on it already, by the server's account, and is left alone. */
  conflict: boolean;
  /** No shift, but tips, sales or a note: the new shift goes on beside them, and they stay. */
  kept: boolean;
}

/**
 * What stands on the days the photo named, by the server's account, or null
 * where it could not be asked. One read for the whole stretch, and not the
 * month the screen opened on: a rota read off a wall runs into the next
 * month, and a day there read as free whatever was on it.
 */
export const standingOn = async (call: Call, rows: ParsedRow[]): Promise<Map<string, CalendarDayData> | null> => {
  const dates = rows.map((row) => row.date).sort();

  if (dates.length === 0) return new Map();

  try {
    const read = await call<DaysResponse>(`/shifter/v1/days?from=${dates[0]}&to=${dates[dates.length - 1]}`);

    return new Map(read.days.map((day) => [day.date, day]));
  } catch {
    return null;
  }
};

/** A row marked by what stands on its day: taken where a shift is there, kept beside where only money or a note is. */
export const marked = (row: Draft, standing: Map<string, CalendarDayData>): Draft => {
  const day = standing.get(row.date);
  const taken = (day?.shifts.length ?? 0) > 0;

  return {
    ...row,
    conflict: taken,
    kept:
      day !== undefined &&
      !taken &&
      ((day.tips ?? 0) !== 0 || (day.tips_cash ?? 0) !== 0 || (day.sales ?? []).length > 0 || (day.note ?? '') !== ''),
  };
};
