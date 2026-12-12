import { api, ApiError } from '@/lib/api';
import { inTurn, tellDay } from '@/lib/day-writes';
import { placedWorked } from '@/lib/shift-window';
import { CalendarDayData, DaySave, DaysResponse, ShiftTemplate, toSavePayload } from '@/lib/types';
import { useOutbox } from '@/store/outbox';

/**
 * Reads a day, changes it, writes it back. `change` answers false to leave the
 * day as it is. A day that moved between the read and the write, as a server
 * closing the shift would move it, is read once more rather than given up on:
 * the change is made again on what the day is now, so nothing written there in
 * between is lost.
 */
export const rewriteDay = (
  date: string,
  change: (payload: DaySave, day: CalendarDayData | undefined) => boolean,
): Promise<boolean> =>
  inTurn(date, async () => {
    // Whatever is held for this day first: this write would move the version
    // out from under it.
    await useOutbox.getState().settle(date);

    for (let attempt = 0; ; attempt += 1) {
      const summary = await api<DaysResponse>(`/shifter/v1/days?from=${date}&to=${date}`);
      const day: CalendarDayData | undefined = summary.days[0];
      const payload = toSavePayload(day);

      if (!change(payload, day)) return false;

      try {
        const answer = await api<CalendarDayData>(`/shifter/v1/days/${date}`, {
          method: 'PUT',
          body: payload,
        });

        tellDay(date, answer);

        return true;
      } catch (caught) {
        if (attempt > 0 || !(caught instanceof ApiError) || caught.status !== 409) throw caught;
      }
    }
  });

/**
 * Adds one shift of a template to a day, next to whatever the day already
 * holds. It is counted worked or planned by the line a painted stroke goes by,
 * so a deal struck for a day already gone by lands as the shift that was
 * worked rather than a plan nobody will ever tick.
 */
export const addShiftToDay = (
  template: Pick<ShiftTemplate, 'id' | 'start_time' | 'end_time' | 'week_hours' | 'auto_clock'>,
  date: string,
  now = new Date(),
): Promise<boolean> =>
  rewriteDay(date, (payload) => {
    payload.shifts.push({
      shift_id: template.id,
      worked: placedWorked(template, date, now),
      needs_cover: false,
      actual_start: null,
      actual_end: null,
      break_minutes: null,
      revenue: null,
    });

    return true;
  });
