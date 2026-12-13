import { api } from '@/lib/api';
import type * as Wire from '@/lib/api-schema';
import { useLang } from '@/lib/i18n';

const BASE = '/shifter/v1/assistant';

/*
 * The assistant's answers are the server's DTOs, generated into
 * shared/api/schema.ts. What is written here is only what the phone knows
 * better than the wire does: which words a role, a kind or a tone can be, and
 * fields an older server leaves out.
 */

/** AssistantMessageDto. source is 'model' when a model worded it, 'local' when the app did, null on your own. */
export interface AssistantMessage extends Omit<Wire.AssistantMessageDto, 'role'> {
  role: 'user' | 'assistant';
}

/** Gap: a figure the assistant asks for. */
export interface AssistantGap extends Omit<Wire.Gap, 'kind'> {
  kind: 'tips' | 'revenue' | 'pool';
}

export type AssistantReport = Wire.AssistantReportDto;

/** One line of a block: a sentence, sometimes a figure worth setting apart. */
export interface BriefLine extends Omit<Wire.BriefLineDto, 'tone'> {
  /** 'good' or 'warn'. Colour is meaning here, never decoration. */
  tone: 'good' | 'warn' | null;
}

export interface BriefBlock extends Omit<Wire.BriefBlockDto, 'lines'> {
  lines: BriefLine[];
}

/** BriefTodayDto, as far as the phone reads it. */
export interface Brief extends Pick<Wire.BriefTodayDto, 'date' | 'headline' | 'body' | 'tip' | 'mood' | 'source'> {
  /** Whether this account's figures go to the outside model to be worded: then our own words stand only until its words are in. Absent from an older server. */
  model_wording?: Wire.BriefTodayDto['model_wording'];
}

/** The figures the blocks were built from, which the chart under them draws. */
export type BriefFacts = Pick<
  Wire.BriefFacts,
  'monthEarned' | 'projectedMonth' | 'bestDayAmount' | 'bestDayDate' | 'daysToPayday' | 'goal'
>;

/** BriefPageDto: the blocks with the facts they were built from. */
export interface BriefPage {
  blocks: BriefBlock[];
  /** Null from a server that answers with the blocks alone. */
  facts: BriefFacts | null;
}

/** The request for the day page while it is out: the card and the chart under it mount together, and either may ask first. */
let shared: { path: string; answer: Promise<BriefPage> } | null = null;

/**
 * The blocks and the facts in one request. The card asks for the blocks and
 * the chart for the facts, and whichever asks second while the first is out
 * is answered by it: the server reads the month once, and the account's
 * request limit is spent once. Nothing is kept once it has answered, so a
 * screen opened after a save or by somebody else signed in asks afresh.
 */
function briefPage(today: string): Promise<BriefPage> {
  const path = `/shifter/v1/brief/blocks?date=${today}&lang=${useLang.getState().lang}&with=facts`;

  if (shared !== null && shared.path === path) return shared.answer;

  const answer = api<BriefPage | BriefBlock[]>(path).then((page) =>
    // A server from before the facts rode along answers with the blocks alone.
    Array.isArray(page) ? { blocks: page, facts: null } : page,
  );

  const entry = { path, answer };

  shared = entry;

  const done = () => {
    if (shared === entry) shared = null;
  };

  answer.then(done, done);

  return answer;
}

export const assistant = {
  messages: () => api<AssistantMessage[]>(`${BASE}/messages`),
  ask: (text: string, from: string, to: string, today: string) =>
    // The answer is written in the app's language; without it the server
    // wrote Russian to everybody.
    api<AssistantMessage>(`${BASE}/ask`, { method: 'POST', body: { text, from, to, today, lang: useLang.getState().lang } }),
  clear: () => api<void>(`${BASE}/messages`, { method: 'DELETE' }),
  report: (from: string, to: string) =>
    api<AssistantReport>(`${BASE}/report?from=${from}&to=${to}&lang=${useLang.getState().lang}`),
  gaps: (today: string) =>
    api<AssistantGap[]>(`${BASE}/gaps?today=${today}&lang=${useLang.getState().lang}`),
  answerGap: (kind: string, date: string, shiftId: number | null, value: number) =>
    api<void>(`${BASE}/gaps`, { method: 'POST', body: { kind, date, shift_id: shiftId, value } }),
  // The language goes with the request rather than being remembered on the account: the brief is cached per day…
  brief: (today: string) =>
    api<Brief>(`/shifter/v1/brief/today?date=${today}&lang=${useLang.getState().lang}`),
  page: briefPage,
};
