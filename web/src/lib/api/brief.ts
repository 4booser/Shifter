import { todayKey } from '@/lib/calendar/calendar-date';

import { api } from './http';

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

/** The figures the blocks were built from, which the chart beside them draws. */
export interface BriefFacts {
  monthEarned: number;
  projectedMonth: number | null;
  bestDayAmount: number | null;
  bestDayDate: string | null;
  daysToPayday: number | null;
  goal: number | null;
}

export interface Brief {
  date: string;
  headline: string;
  body: string;
  tip: string | null;
  mood: string | null;
  /** "model" when a model worded it, "local" when the app did. */
  source: string;
  /**
   * Whether this account's figures go to the outside model to be worded:
   * then words of our own are ours only until the model's are in. Absent from
   * a server older than the question.
   */
  model_wording?: boolean;
}

export interface BriefPage {
  blocks: BriefBlock[];
  /** Null from a server that answers with the blocks alone. */
  facts: BriefFacts | null;
}

/** How long the card and the chart beside it share one answer: they mount together, and either may ask first. */
const SHARED_MS = 10_000;

export const briefApi = {
  /** The paragraph. It may take a moment longer than the rest, so nothing else waits for it. */
  today: (lang: string, money: string) =>
    api<Brief>(`/shifter/v1/brief/today?date=${todayKey()}&lang=${lang}&${money}`),

  /**
   * The blocks and the facts in one request. The card asks for the blocks and
   * the chart for the facts; the same address, so whichever asks second is
   * answered by the first, and the month is read on the server once.
   */
  page: async (lang: string, money: string): Promise<BriefPage> => {
    const answer = await api<BriefPage | BriefBlock[]>(
      `/shifter/v1/brief/blocks?date=${todayKey()}&lang=${lang}&${money}&with=facts`,
      { keep: SHARED_MS },
    );

    // A server from before the facts rode along answers with the blocks
    // alone, for the minute a release takes to reach both halves.
    return Array.isArray(answer) ? { blocks: answer, facts: null } : answer;
  },
};
