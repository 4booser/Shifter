import { CalendarDayData, DaysResponse, toSavePayload } from './types';

/** The app's one door to the backend, handed in so that this runs without a phone under it. */
type Call = <T>(path: string, options?: { method?: string; body?: unknown }) => Promise<T>;

/**
 * Writes cash put on the card after a shift into that day's tips, as cash.
 *
 * The day is read afresh and sent back on the version it was read at. The bank
 * screen holds the month as it was when the screen opened, and a day built
 * from that copy and sent without a version wrote over whatever another device
 * had put there since: a shift ticked as worked, a note, the tips themselves.
 * A day that moved between the read and the write is refused, read again and
 * written once more; refused a second time, the refusal is the answer.
 *
 * The cash is added to the tips and to their cash part both: the tips are the
 * evening's whole, the cash part is how much of it came in notes, and the
 * server keeps the part within the whole. Added to the part alone, on a day
 * with no tips written down, it was cut to nothing.
 */
export async function addCashTip(call: Call, date: string, amount: number): Promise<CalendarDayData> {
  for (let attempt = 0; ; attempt += 1) {
    const read = await call<DaysResponse>(`/shifter/v1/days?from=${date}&to=${date}`);
    const day = read.days.find((entry) => entry.date === date);
    const payload = toSavePayload(day);
    // Somebody may have written part of the evening down by hand: added to it, never in place of it.
    const tips = day?.tips ?? 0;
    const cash = Math.min(day?.tips_cash ?? 0, tips);

    payload.tips = round(tips + amount);
    payload.tips_cash = round(cash + amount);

    try {
      return await call<CalendarDayData>(`/shifter/v1/days/${date}`, { method: 'PUT', body: payload });
    } catch (caught) {
      if (attempt === 0 && (caught as { status?: number } | null)?.status === 409) continue;

      throw caught;
    }
  }
}

/** Kopecks: two cash top-ups of 0.1 and 0.2 are 0.3, not 0.30000000000000004. */
const round = (value: number) => Math.round(value * 100) / 100;
