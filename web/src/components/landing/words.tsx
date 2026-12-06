'use client';

import { createContext, useContext } from 'react';

import { pluralWord } from '@/lib/i18n/plural';

import type { LandingLang } from './paths';

/** English phrase → the page's own, like the app's dictionaries, but only the landing's few hundred phrases. */
export type LandingWords = Record<string, string>;

/*
 * The landing's words travel as data from its page, which is rendered on the
 * server at build time, rather than as an import here: imported, every
 * language's text would sit in the script the page downloads. The app's own
 * dictionaries are not used for the same reason — they are hundreds of
 * kilobytes for a page that needs a few.
 */
const Words = createContext<{ lang: LandingLang; words: LandingWords }>({ lang: 'ru', words: {} });

export function LandingWordsProvider({
  lang,
  words,
  children,
}: {
  lang: LandingLang;
  words: LandingWords;
  children: React.ReactNode;
}) {
  return <Words.Provider value={{ lang, words }}>{children}</Words.Provider>;
}

/**
 * The landing's translator. Named `say` rather than `t` because the app's
 * dictionary check reads every call of t in the code and would look for these
 * phrases in the app's dictionaries; the landing's own test reads the calls of say.
 */
export function useSay() {
  const { lang, words } = useContext(Words);

  return {
    lang,
    say: (key: string) => words[key] ?? key,
    /** A sum in hryvnia, grouped the reader's way: «₴1 350». */
    uah: (value: number) => `₴${Math.round(value).toLocaleString(lang)}`,
    /** The word after a number, bent the reader's way: «5 смен», «5 змін». */
    word: (count: number, key: string) => pluralWord(lang, key, count),
  };
}
