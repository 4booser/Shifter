import { api } from '@/lib/api/http';
import type * as Wire from '@/lib/api/schema';
import { moneyParams, moneyQuery } from '@/lib/settings/money-params';
import type { Settings } from '@/lib/settings/settings';

const BASE = '/shifter/v1/assistant';

/** Source is 'model' when a model worded it, 'local' when the app did, null on your own. */
export interface AssistantMessage extends Omit<Wire.AssistantMessageDto, 'role'> {
  role: 'user' | 'assistant';
}

/** A blank in your own record the assistant would like filled. */
export interface AssistantGap extends Omit<Wire.Gap, 'kind'> {
  kind: 'tips' | 'revenue' | 'pool';
}

export type AssistantStat = Wire.AssistantStatDto;

export type AssistantReport = Wire.AssistantReportDto;

/**
 * The case for a raise at one place, assembled out of the person's own
 * record. months_since_raise counts since the rate last moved, or since they
 * started; points are the facts in the order they are worth saying; message
 * is something they can send as it is, null where there is no case yet;
 * weakness says why the case is thin, where it is.
 */
export type RaiseCase = Wire.RaiseCaseDto;

export const assistantApi = {
  /** The case for a raise, per place, strongest first, its letter in the reader's language. */
  raise: (lang: string) => api<RaiseCase[]>(`${BASE}/raise?lang=${lang}`),
  messages: () => api<AssistantMessage[]>(`${BASE}/messages`),
  /** The answer writes its sums the way the page does, from the settings given. */
  ask: (text: string, from: string, to: string, today: string, settings: Settings) =>
    api<AssistantMessage>(`${BASE}/ask`, { body: { text, from, to, today, money: moneyParams(settings), lang: settings.language } }),
  clear: () => api<void>(`${BASE}/messages`, { method: 'DELETE' }),
  report: (from: string, to: string, settings: Settings) =>
    api<AssistantReport>(`${BASE}/report?from=${from}&to=${to}&lang=${settings.language}&${moneyQuery(settings)}`),
  gaps: (today: string, lang: string) => api<AssistantGap[]>(`${BASE}/gaps?today=${today}&lang=${lang}`),
  answerGap: (kind: string, date: string, shiftId: number | null, value: number) =>
    api<void>(`${BASE}/gaps`, { body: { kind, date, shift_id: shiftId, value } }),
};
