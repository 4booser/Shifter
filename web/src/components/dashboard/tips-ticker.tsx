'use client';

import { useMemo } from 'react';

import { useI18n } from '@/lib/i18n';

/**
 * A slow ribbon of things worth knowing, riding between the tiles and the
 * insights. A third element marks a tip that needs a keyboard or a mouse:
 * on a phone «hold Alt» and «Cmd+Z» are advice nobody can take.
 */
const TIPS: readonly (readonly [string, string, 'keys'?])[] = [
  ['⌘K', 'The palette opens with Cmd+K — every page and action is three keystrokes away.', 'keys'],
  ['📸', 'A photo of the wall schedule imports itself: Import from photo on the calendar.'],
  ['🔁', 'A whole week repeats in one tap: Repeat last week, on the calendar sidebar.'],
  ['🎨', 'Colour schemes paint the month by rule — shifts, weekends, holidays.'],
  ['📆', 'Your shifts can appear in Google or Apple Calendar: Account → Calendar feed.'],
  ['🔐', 'Two-factor sign-in lives in Account — codes from any authenticator app.'],
  ['🤖', 'The Telegram bot answers «сегодня», «неделя» and clocks you in with «начал».'],
  ['👥', 'A crew rota shows who works when — money stays private unless someone shares.'],
  ['✨', 'The gig board takes one-night covers and permanent seats — 36 trades.'],
  ['🙋', 'Looking for work? Post your card under Gigs → People — venues browse it.'],
  ['↩️', 'Cmd+Z undoes up to twenty calendar steps, including bulk paints.', 'keys'],
  ['🖱️', 'Drag a shift chip between days; hold Alt to copy it instead.', 'keys'],
  ['⌨️', 'Arrow keys walk the grid, Enter opens a day, digits 1–9 drop the n-th template.', 'keys'],
  ['⏱️', 'A running shift keeps ticking even if you close the tab — the clock is the wall clock.'],
  ['💸', 'Record what the venue actually paid on Payouts — the difference is shown, not hidden.'],
  ['📊', 'The what-if sliders on Statistics turn «one more shift a week» into money and a date.'],
  ['🏝️', 'The year report at the trophy icon tells your whole year as a story.'],
  ['🎯', 'Set a goal on Statistics and a push congratulates you the day you cross it.'],
  ['🧵', 'Your avatar can be woven from your own last four weeks — Account → Your face here.'],
  ['📤', 'Everything you ever entered exports as ZIP in one click — it is your data.'],
  ['🌙', 'Themes, language, corner rounding and text size are in Settings: the sliders button by the calendar, or ⌘K → «Settings».'],
  ['📱', 'The iOS and Android app is in the works — the same shifts and money, in Russian and Ukrainian.'],
];

/** The tips worth showing on this device: all of them, or on a touch screen the ones a finger can follow. */
export function tipsFor(touch: boolean): (readonly [string, string])[] {
  return TIPS.filter((tip) => !touch || tip[2] !== 'keys').map(([icon, text]) => [icon, text] as const);
}

export function TipsTicker() {
  const { t } = useI18n();

  // A stable shuffle per mount: rotate by a random offset, cheap and enough.
  const tips = useMemo(() => {
    const own = tipsFor(matchMedia('(pointer: coarse)').matches);
    const offset = Math.floor(Math.random() * own.length);

    return [...own.slice(offset), ...own.slice(0, offset)];
  }, []);

  return (
    /* Under the calendar on a phone: above it, it was one more thing between a person and the month. */
    <section className="reveal relative max-sm:order-1 overflow-hidden rounded-(--radius) border border-border bg-surface py-2 [mask-image:linear-gradient(90deg,transparent,black_6%,black_94%,transparent)]" aria-label={t('Tips')}>
      <div className="landing-marquee flex w-max gap-6 whitespace-nowrap px-4">
        {[...tips, ...tips].map(([icon, text], index) => (
          <span key={index} className="flex items-center gap-2 text-[0.82rem] text-muted">
            <span aria-hidden>{icon}</span>
            {t(text)}
          </span>
        ))}
      </div>
    </section>
  );
}
