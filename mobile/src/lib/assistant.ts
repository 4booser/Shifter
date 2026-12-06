import { api } from '@/lib/api';
import { useLang } from '@/lib/i18n';

const BASE = '/shifter/v1/assistant';

export interface AssistantMessage {
  id: number;
  role: 'user' | 'assistant';
  text: string;
  /** 'model' when a model worded it, 'local' when the app did, null on your own. */
  source: string | null;
  created_at: string;
}

export interface AssistantGap {
  id: string;
  kind: 'tips' | 'revenue' | 'pool';
  question: string;
  date: string;
  shift_id: number | null;
  shift_name: string | null;
  suggestion: number | null;
}

export interface AssistantReport {
  title: string;
  from: string;
  to: string;
  summary: string;
  paragraphs: string[];
  stats: { label: string; value: string; hint: string | null }[];
  source: string;
}

/** One line of a block: a sentence, sometimes a figure worth setting apart. */
export interface BriefLine {
  text: string;
  value: string | null;
  /** 'good' or 'warn'. Colour is meaning here, never decoration. */
  tone: 'good' | 'warn' | null;
}

export interface BriefBlock {
  kind: string;
  emoji: string;
  title: string;
  lines: BriefLine[];
}

export interface Brief {
  date: string;
  headline: string;
  body: string;
  tip: string | null;
  mood: string | null;
  source: string;
  /** Whether this account's figures go to the outside model to be worded: then our own words stand only until its words are in. Absent from an older server. */
  model_wording?: boolean;
}

/** The figures the blocks were built from, which the chart under them draws. */
export interface BriefFacts {
  monthEarned: number;
  projectedMonth: number | null;
  bestDayAmount: number | null;
  bestDayDate: string | null;
  daysToPayday: number | null;
  goal: number | null;
}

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
