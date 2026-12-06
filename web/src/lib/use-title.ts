'use client';

import { useEffect } from 'react';

import { useI18n } from '@/lib/i18n';

/** Names the browser tab after the page. */
let pageTitle = 'Shifter';
let liveOverride: string | null = null;

let guard: MutationObserver | null = null;

const wanted = () => liveOverride ?? pageTitle;

/*
 * The layout's metadata renders a <title> of its own, and React writes its
 * «Shifter» back into that element whenever it renders the head again —
 * after hydration and on every move between pages, which is after the page
 * has named itself. Watching the element and putting the page's name back
 * is what keeps the name; setting it once only won the race now and then.
 */
function keep(): void {
  if (guard !== null || typeof MutationObserver === 'undefined') return;

  const element = document.querySelector('title');

  if (element === null) return;

  guard = new MutationObserver(() => {
    if (document.title !== wanted()) document.title = wanted();
  });
  guard.observe(element, { childList: true, characterData: true, subtree: true });
}

const apply = () => {
  if (document.title !== wanted()) document.title = wanted();

  keep();
};

export function setLiveTitle(text: string | null): void {
  liveOverride = text;
  apply();
}

/** The tab's words for a page: its name, what it is about where that matters, and the app. */
export function pageTitleOf(name: string, detail?: string | null): string {
  return detail ? `${name} · ${detail} — Shifter` : `${name} — Shifter`;
}

/**
 * Names the tab after the page, and gives the name back when the page goes.
 *
 * The detail is for pages somebody prints: the browser names a saved PDF
 * after the title, so a payslip should be «Payslip · Anna · 1–31 March», not
 * «Shifter.pdf» or the title of whatever page was open before it.
 */
export function useTitle(key: string, detail?: string | null): void {
  const { t, lang } = useI18n();
  const name = t(key);

  useEffect(() => {
    pageTitle = pageTitleOf(name, detail);
    apply();
    document.documentElement.lang = lang;

    // Without this the next page inherits the title of this one until it
    // sets its own — and a page that never did kept it for good.
    return () => {
      pageTitle = 'Shifter';
      apply();
    };
  }, [name, detail, lang]);
}
