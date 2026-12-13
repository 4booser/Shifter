import type * as Wire from '@/lib/api/schema';
import { todayKey } from '@/lib/calendar/calendar-date';

import { api } from './http';

/*
 * The shapes are the server's, generated into shared/api/schema.ts. What is
 * written here is what the page knows better than the wire: which words a
 * tone can be, a field an older server leaves out, and the facts a page
 * stands in for when the server answered with the blocks alone.
 */

/** One line of a block: a sentence, sometimes a figure worth setting apart. */
export interface BriefLine extends Omit<Wire.BriefLineDto, 'tone'> {
  /** 'good' or 'warn'. Colour is meaning here, never decoration. */
  tone: 'good' | 'warn' | null;
}

export interface BriefBlock extends Omit<Wire.BriefBlockDto, 'lines'> {
  lines: BriefLine[];
}

/** The figures the blocks were built from, which the chart beside them draws. */
export type BriefFacts = Wire.BriefFacts;

/** BriefTodayDto. Source is "model" when a model worded it, "local" when the app did. */
export interface Brief extends Omit<Wire.BriefTodayDto, 'model_wording'> {
  /**
   * Whether this account's figures go to the outside model to be worded:
   * then words of our own are ours only until the model's are in. Absent from
   * a server older than the question.
   */
  model_wording?: boolean;
}

export interface BriefPage extends Omit<Wire.BriefPageDto, 'blocks' | 'facts'> {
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
