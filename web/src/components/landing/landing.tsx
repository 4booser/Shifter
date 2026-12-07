'use client';

import Link from 'next/link';

import { useRouter } from 'next/navigation';
import { useEffect, useRef, useState } from 'react';

import { authApi } from '@/lib/api/auth';
import { HttpError, readSession } from '@/lib/api/http';
import { GIG_CATEGORIES } from '@/lib/api/gigs';
import { useReveal } from '@/lib/fx';
import { Icon } from '@/components/ui/icon';
import { CalendarDemo, GigsDemo, LiveShiftDemo, StretchWeekDemo, WhatIfDemo } from '@/components/landing/demos';
import { BankForecastDemo, ReceiptDemo } from '@/components/landing/toys';
import { LANDING_PATHS, type LandingLang } from '@/components/landing/paths';
import { LandingWordsProvider, useSay, type LandingWords } from '@/components/landing/words';

/** The public face, staged as the thing the product is about: one shift. */
const THEMES = [
  { id: 'cream', label: 'Cream', dot: '#4f46e5', vars: {} },
  {
    id: 'night',
    label: 'Night',
    dot: '#7b7ef5',
    vars: {
      '--bg': '#14131a', '--bg-veil': 'none', '--surface': '#1d1c25', '--surface-2': '#26242f',
      '--border': '#32303d', '--border-strong': '#4a4759', '--text': '#eceef2',
      '--muted': '#a3a1b0', '--faint': '#6f6d7d', '--accent': '#7b7ef5',
      '--accent-soft': 'rgb(123 126 245 / 16%)', '--good': '#4fc98d',
    },
  },
  {
    id: 'mint',
    label: 'Mint',
    dot: '#0d9488',
    vars: {
      '--bg': '#eef4f1', '--surface': '#fbfdfc', '--surface-2': '#e4eeea', '--border': '#d2e2db',
      '--border-strong': '#a9c6ba', '--accent': '#0d9488', '--accent-hover': '#12a898',
      '--accent-soft': 'rgb(13 148 136 / 12%)',
    },
  },
  {
    id: 'rose',
    label: 'Sunset',
    dot: '#db2777',
    vars: {
      '--bg': '#f7f0ef', '--surface': '#fdfafa', '--surface-2': '#f3e8e7', '--border': '#e8d7d5',
      '--border-strong': '#d0b3af', '--accent': '#db2777', '--accent-hover': '#e5378a',
      '--accent-soft': 'rgb(219 39 119 / 12%)',
    },
  },
] as const;

/** The night sky of the hero: a fixed dark palette, deliberately NOT the theme tokens — the hero is a scene, not… */
const NIGHT = {
  bg: 'radial-gradient(120% 90% at 70% -10%, #232043 0%, #14121f 48%, #0d0c14 100%)',
  ink: '#f0eff7',
  muted: '#a7a5b8',
  faint: '#67657a',
  accent: '#8b8ef7',
  good: '#4fc98d',
  line: 'rgb(240 239 247 / 12%)',
} as const;

/** One chapter stamp: the hour badge that carries the shift-story spine. */
function Hour({ time, children }: { time: string; children: React.ReactNode }) {
  return (
    <div className="reveal mb-5 flex items-center gap-3">
      <span className="rounded-full border border-border bg-surface px-3 py-1 font-mono text-[0.82rem] font-bold tabular text-(--accent-read)">
        {time}
      </span>
      <span className="h-px flex-1 bg-border" aria-hidden />
      <h2 className="text-right text-[1.5rem] font-extrabold tracking-tight md:text-[1.8rem]">{children}</h2>
    </div>
  );
}

/** Drifting dust in the hero — cheap ambience, killed for reduced motion. */
function NightDust() {
  const canvas = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    const node = canvas.current;

    if (node === null) return;
    if (window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;

    const context = node.getContext('2d');

    if (context === null) return;

    let width = (node.width = node.offsetWidth);
    let height = (node.height = node.offsetHeight);

    const motes = Array.from({ length: 42 }, () => ({
      x: Math.random() * width,
      y: Math.random() * height,
      r: 0.6 + Math.random() * 1.6,
      vx: -0.08 + Math.random() * 0.16,
      vy: -0.28 - Math.random() * 0.3,
      a: 0.12 + Math.random() * 0.4,
    }));

    let frame = 0;

    const draw = () => {
      context.clearRect(0, 0, width, height);

      for (const mote of motes) {
        mote.x += mote.vx;
        mote.y += mote.vy;

        if (mote.y < -4) {
          mote.y = height + 4;
          mote.x = Math.random() * width;
        }

        context.beginPath();
        context.arc(mote.x, mote.y, mote.r, 0, Math.PI * 2);
        context.fillStyle = `rgb(139 142 247 / ${mote.a})`;
        context.fill();
      }

      frame = requestAnimationFrame(draw);
    };

    const resize = () => {
      width = node.width = node.offsetWidth;
      height = node.height = node.offsetHeight;
    };

    window.addEventListener('resize', resize);
    frame = requestAnimationFrame(draw);

    return () => {
      cancelAnimationFrame(frame);
      window.removeEventListener('resize', resize);
    };
  }, []);

  return <canvas ref={canvas} className="pointer-events-none absolute inset-0 h-full w-full" aria-hidden />;
}

/**
 * Why the example did not open, in the page's own language. The landing loads
 * none of the app's dictionaries, so the shared sentences are its own here.
 */
function exampleRefusal(caught: unknown, say: (key: string) => string): string {
  if (caught instanceof HttpError && caught.status === 429) {
    const minutes = Math.max(1, Math.ceil((caught.retryAfter ?? 900) / 60));

    return say(
      'Several examples were just opened from this address. Try again in {minutes} min — or set up your own account, it is free.',
    ).replace('{minutes}', String(minutes));
  }

  if (caught instanceof TypeError) return say('The server did not answer. Check the connection and try again.');

  return say('The example did not open just now. Try again a little later.');
}

/** The landing in one language: the words are handed in by its page, which reads them on the server. */
export function Landing({ lang, words }: { lang: LandingLang; words: LandingWords }) {
  return (
    <LandingWordsProvider lang={lang} words={words}>
      <LandingPage lang={lang} />
    </LandingWordsProvider>
  );
}

/** Remembers the language somebody picked here, so the app opens in it and the Russian page stops sending them on. */
function remember(lang: LandingLang): void {
  try {
    const stored = JSON.parse(localStorage.getItem('shifter.settings') ?? '{}') as Record<string, unknown> | null;

    localStorage.setItem('shifter.settings', JSON.stringify({ ...(stored ?? {}), language: lang }));
  } catch {
    // Without storage the choice lasts as long as the address does.
  }
}

function LandingPage({ lang }: { lang: LandingLang }) {
  const { say } = useSay();
  const router = useRouter();
  const revealHost = useReveal<HTMLDivElement>();

  // The script in the page does this before anything is drawn; this is for an
  // arrival the script did not see, by a link inside the app.
  useEffect(() => {
    if (readSession() !== null) router.replace('/dashboard');
  }, [router]);

  // The document reads in the page's language for as long as the page is on
  // screen, and goes back to whatever the app had set when it leaves.
  useEffect(() => {
    const root = document.documentElement;
    const before = root.lang;

    root.lang = lang;

    return () => {
      root.lang = before;
    };
  }, [lang]);

  /** «See it on an example»: the server makes a short-lived account and lets the visitor straight in. */
  const [showing, setShowing] = useState(false);
  /** Why the example did not open, said under the button on the first press. */
  const [exampleError, setExampleError] = useState<string | null>(null);

  const example = async () => {
    if (showing) return;

    setShowing(true);
    setExampleError(null);

    try {
      await authApi.demo();
      location.assign('/dashboard');
    } catch (caught) {
      // Said here, where it was pressed: sending the person on to the sign-in
      // page lost the reason, and they only saw it after pressing again.
      setShowing(false);
      setExampleError(exampleRefusal(caught, say));
    }
  };

  const [theme, setTheme] = useState(0);

  return (
    <div
      id="top"
      lang={lang}
      ref={revealHost}
      className="min-h-dvh bg-(--bg) text-ink transition-colors duration-300"
      style={THEMES[theme].vars as React.CSSProperties}
    >
      {/* ==== Top bar ==== */}
      <header className="app-chrome sticky top-0 z-40 border-b border-border bg-(--bg)/85 backdrop-blur-md">
        <div className="mx-auto flex max-w-6xl items-center gap-3 px-4 py-3">
          <span className="flex items-center gap-2 text-[1.05rem] font-extrabold tracking-tight">
            <span className="grid h-8 w-8 place-items-center rounded-[10px] bg-(--accent) text-(--accent-ink)">S</span>
            Shifter
          </span>
          <span className="ml-3 hidden items-center gap-1.5 sm:flex" title={say('Try on a theme — the app has even more')}>
            {THEMES.map((entry, index) => (
              <button
                key={entry.id}
                type="button"
                aria-label={say(entry.label)}
                className={`h-5 w-5 rounded-full border-2 transition-transform hover:scale-110 ${theme === index ? 'scale-110 border-ink/60' : 'border-transparent'}`}
                style={{ background: entry.dot }}
                onClick={() => setTheme(index)}
              />
            ))}
          </span>
          <nav className="ml-auto flex items-center gap-2">
            {/* A phone's top bar has no room for it next to the two buttons;
                there it waits in the footer, and a Ukrainian phone is sent
                to its page before anything is drawn anyway. */}
            <LanguageSwitch lang={lang} className="hidden sm:flex" />
            <Link href="/login" className="btn btn-quiet btn-sm">
              {say('Sign in')}
            </Link>
            <Link href="/register" className="btn btn-primary btn-sm">
              {say('Start free')}
            </Link>
          </nav>
        </div>
      </header>

      {/* ==== 16:00 · The night scene ==== */}
      <section
        className="relative overflow-hidden"
        style={{ background: NIGHT.bg, color: NIGHT.ink }}
      >
        <NightDust />
        {/* The first screen rises on its own, in CSS: it is in the HTML from
            the build, and an entrance that waited for the script (.reveal)
            would hold the first thing anybody reads until the whole page had
            loaded, and forever without JavaScript. */}
        <div className="relative mx-auto max-w-6xl px-4 pb-16 pt-16 md:pt-24">
          <p
            className="rise mb-4 inline-flex items-center gap-2 rounded-full border px-3 py-1 font-mono text-[0.78rem] font-bold tabular"
            style={{ borderColor: NIGHT.line, color: NIGHT.muted }}
          >
            <span className="h-1.5 w-1.5 animate-pulse rounded-full" style={{ background: NIGHT.good }} />
            {say('16:00 · the shift begins')}
          </p>

          <div className="grid items-center gap-10 md:grid-cols-[1.2fr_1fr]">
            <div>
              <h1 className="rise max-w-2xl text-balance text-[clamp(2.4rem,6.5vw,4.3rem)] font-extrabold leading-[1.02] tracking-[-0.02em]">
                {say('You work the shift.')}
                <br />
                <span style={{ color: NIGHT.accent }}>{say('It counts the money.')}</span>
              </h1>
              <p className="rise mt-5 max-w-xl text-balance text-[1.08rem]" style={{ color: NIGHT.muted }}>
                {say(
                  'Shifter is a calendar for people who live by shifts: bar, kitchen, floor, delivery. Hours, rates, tips, nights and overtime count themselves while you work. Then it checks that you were paid what you are owed.',
                )}
              </p>

              <div className="rise mt-8 flex flex-wrap items-center gap-3">
                <Link href="/register" className="btn btn-primary !px-6 !py-3 !text-[1rem]">
                  {say('Open in the browser — free')}
                </Link>
                <a href="#shift" className="btn !border-0 !px-5 !py-3 !text-[0.95rem]" style={{ background: 'rgb(240 239 247 / 9%)', color: NIGHT.ink }}>
                  {say('Live a shift in a minute ↓')}
                </a>
                {/* Half a year of somebody else's work, one press away. */}
                <button
                  type="button"
                  className="btn !border-0 !px-5 !py-3 !text-[0.95rem]"
                  style={{ background: 'rgb(240 239 247 / 9%)', color: NIGHT.ink }}
                  onClick={() => void example()}
                  disabled={showing}
                >
                  {showing ? say('Preparing the example…') : say('See it on an example →')}
                </button>
              </div>
              {exampleError !== null && (
                <p role="alert" className="mt-3 max-w-xl text-[0.9rem] font-semibold" style={{ color: NIGHT.ink }}>
                  {exampleError}{' '}
                  <Link href="/register" className="underline" style={{ color: NIGHT.accent }}>
                    {say('Create an account')}
                  </Link>
                </p>
              )}

              <p className="rise mt-6 font-mono text-[0.78rem]" style={{ color: NIGHT.faint }}>
                {say('free · no card · the web already works · iOS and Android in development')}
              </p>
            </div>

            <div className="rise">
              <LiveShiftDemo />
              <p className="mt-2 text-center font-mono text-[0.72rem]" style={{ color: NIGHT.faint }}>
                {say('this is not a video — the timer is real, press it')}
              </p>
            </div>
          </div>
        </div>

        {/* the dawn edge: night dissolves into whatever theme the page wears */}
        <div className="h-24 w-full" style={{ background: 'linear-gradient(rgb(13 12 20 / 0%), var(--bg))' }} aria-hidden />
      </section>

      {/* ==== Trades marquee ==== */}
      <section className="reveal -mt-6 mb-14 overflow-hidden border-y border-border bg-surface py-3">
        <div className="landing-marquee flex w-max gap-2 whitespace-nowrap">
          {[...GIG_CATEGORIES, ...GIG_CATEGORIES].map((trade, index) => (
            <span key={`${trade.id}-${index}`} className="chip !border-transparent !bg-transparent !text-[0.85rem] text-muted">
              {trade.emoji} {say(trade.label)}
            </span>
          ))}
        </div>
      </section>

      <main className="mx-auto max-w-6xl px-4">
        {/* ==== 19:30 · The counting hours ==== */}
        <section id="shift" className="pb-16">
          <Hour time="19:30">{say('While you are in the weeds, it counts')}</Hour>
          <p className="reveal -mt-2 mb-6 max-w-2xl text-muted">
            {say(
              'A shift is described once — hours, rate, percentage, nights. After that everything is one tap, and the server does the counting: the client has no arithmetic of its own, so the phone and the web never argue about a figure.',
            )}
          </p>

          <div className="grid grid-cols-1 gap-3 md:grid-cols-6">
            {[
              { icon: 'clock', title: say('Live shift'), text: say('Pressed «started» — hours and money tick on screen. You can set an hour — the shift starts and ends itself.'), span: 'md:col-span-3' },
              { icon: 'calendar', title: say('Calendar in one tap'), text: say('Shift templates paint days like a brush. A photo of the rota from the work chat? The import reads the picture and places the shifts itself.'), span: 'md:col-span-3' },
              { icon: 'wallet', title: say('Nights, overtime, holidays'), text: say("A weekly hours threshold, night and holiday multipliers — your venue's rules, counted without a calculator."), span: 'md:col-span-2' },
              { icon: 'chart', title: say('Tips and sales'), text: say('Cash and card apart, a percentage of sales by item, tip-out to the staff — and all of it shows in the statistics.'), span: 'md:col-span-2' },
              // Only in the iPhone app, which is not in the stores yet: said
              // as coming, beside the ones the web already does.
              { icon: 'mic', title: say('By voice'), text: say('«Thirty-four thousand takings, tips two» — dictation in the iPhone app will parse it and file it into the fields.'), span: 'md:col-span-2', soon: true },
            ].map((cell) => (
              <article key={cell.title} className={`card lift reveal p-4 ${cell.span}`}>
                <span className="mb-2 flex items-center justify-between gap-2">
                  <span className="grid h-9 w-9 place-items-center rounded-(--radius) bg-(--accent-soft) text-(--accent-read)">
                    <Icon name={cell.icon} size={18} />
                  </span>
                  {cell.soon === true && <span className="chip text-[0.72rem] text-muted">{say('soon in the app')}</span>}
                </span>
                <h3 className="mb-1 text-[1rem] font-bold">{cell.title}</h3>
                <p className="text-[0.9rem] text-muted">{cell.text}</p>
              </article>
            ))}
          </div>
        </section>

        {/* ==== 02:00 · Closing the day ==== */}
        <section className="pb-16">
          <Hour time="02:00">{say('Shift closed — the day is already counted')}</Hour>
          <p className="reveal -mt-2 mb-6 max-w-2xl text-muted">
            {say('Do not trust screenshots — touch it. These are real Shifter mechanics with random data: a sandbox, click away.')}
          </p>
          {/* One column of its own width on a phone. An implicit column grew to the
              widest card's least width — the gig rows, 452px — and took the
              page sideways with it on every phone. */}
          <div className="grid grid-cols-1 gap-3 md:grid-cols-2">
            <CalendarDemo />
            <StretchWeekDemo />
            <WhatIfDemo />
            <GigsDemo />
          </div>
        </section>

        {/* ==== 10:00 · The morning the money lands ==== */}
        <section className="pb-16">
          <Hour time="10:00">{say('The morning the money arrives')}</Hour>
          <p className="reveal -mt-2 mb-6 max-w-2xl text-muted">
            {say(
              "Advance and wage by each place's rules. Less arrived than counted — Shifter shows the difference and since which period it runs. And the «Bank» tab reads the statement and says whether you will make it to the next money.",
            )}
          </p>
          <div className="grid grid-cols-1 gap-3 md:grid-cols-2">
            <BankForecastDemo />
            <ReceiptDemo />
          </div>

          <div className="mt-3 grid grid-cols-1 gap-3 md:grid-cols-3">
            {[
              { icon: 'wallet', title: say('Payout check'), text: say('Every period: expected, arrived, difference. An underpayment shows at once, not at the end of the month.') },
              { icon: 'shield', title: say('Bank without a server'), text: say('The monobank statement comes straight into the browser. The token never leaves the device — it is never sent to the server at all.') },
              { icon: 'doc', title: say('Papers in a minute'), text: say('An income statement PDF, a CSV for the accountant, a full export of the account — from the same records as the calendar.') },
            ].map((cell) => (
              <article key={cell.title} className="card lift reveal p-4">
                <span className="mb-2 grid h-9 w-9 place-items-center rounded-(--radius) bg-(--accent-soft) text-(--accent-read)">
                  <Icon name={cell.icon} size={18} />
                </span>
                <h3 className="mb-1 text-[1rem] font-bold">{cell.title}</h3>
                <p className="text-[0.9rem] text-muted">{cell.text}</p>
              </article>
            ))}
          </div>
        </section>

        {/* ==== Monday · The crew ==== */}
        <section className="pb-16">
          <Hour time={say('MON')}>{say('The whole shift, not only you')}</Hour>
          <div className="grid grid-cols-1 gap-3 md:grid-cols-2 lg:grid-cols-4">
            {[
              { icon: 'users', title: say("A shared rota without other people's money"), text: say('A team where everybody has a Shifter account: colleagues see who works when, and shifts land in each one\'s own calendar. Earnings — only for those who switched on «share» themselves.') },
              { icon: 'swap', title: say('Cover in two taps'), text: say("«Need cover» — and the offer goes to the team. The manager's board publishes the whole week.") },
              { icon: 'calendar', title: say('Schedule by link'), text: say('For a crew without accounts: you write the month for everybody — positions, opening hours, «Fill the month» — and drop one link in the chat. Nothing reaches anybody\'s calendar.') },
              // The count is the catalogue's own, so the page cannot fall behind it again.
              { icon: 'spark', title: say('Gig board'), text: say("{count} hospitality roles, one-off shifts and steady work, photos of venues. «I'll come» — and the employer gets exactly the contacts you entered.").replace('{count}', String(GIG_CATEGORIES.length)) },
            ].map((cell) => (
              <article key={cell.title} className="card lift reveal p-4">
                <span className="mb-2 grid h-9 w-9 place-items-center rounded-(--radius) bg-(--accent-soft) text-(--accent-read)">
                  <Icon name={cell.icon} size={18} />
                </span>
                <h3 className="mb-1 text-[1rem] font-bold">{cell.title}</h3>
                <p className="text-[0.9rem] text-muted">{cell.text}</p>
              </article>
            ))}
          </div>
        </section>

        {/* ==== The year · The long game ==== */}
        <section className="pb-16">
          <Hour time={say('YEAR')}>{say('Work adds up to a story')}</Hour>
          <div className="grid grid-cols-1 gap-3 md:grid-cols-2 lg:grid-cols-4">
            {[
              { icon: 'chart', title: say('Statistics without spreadsheets'), text: say('The shape of the week, the best hour, seasons and a «what if» with sliders — how much one more shift adds.') },
              { icon: 'trophy', title: say('Your year'), text: say("The year's story like a wrapped: streaks, records, places — you can share a card without the sums.") },
              { icon: 'doc', title: say('Track record'), text: say('A CV from real shifts — something to show a person with no reason to believe you. And a private chronicle — for you alone.') },
              { icon: 'sun', title: say('Weather and seasons'), text: say('Rainy Fridays against sunny ones, fat and thin months — and how much to put aside in a fat one to even out a lean one.') },
            ].map((cell) => (
              <article key={cell.title} className="card lift reveal p-4">
                <span className="mb-2 grid h-9 w-9 place-items-center rounded-(--radius) bg-(--accent-soft) text-(--accent-read)">
                  <Icon name={cell.icon} size={18} />
                </span>
                <h3 className="mb-1 text-[0.98rem] font-bold">{cell.title}</h3>
                <p className="text-[0.88rem] text-muted">{cell.text}</p>
              </article>
            ))}
          </div>
        </section>

        {/* ==== Principles ticket ==== */}
        <section className="reveal mx-auto mb-16 max-w-2xl">
          <div className="card !p-0 shadow-(--shadow-lg)">
            <div className="border-b border-border px-5 py-4">
              <p className="font-mono text-[0.72rem] font-bold uppercase tracking-[0.14em] text-faint">{say('Shift rules · built into the code')}</p>
              <h2 className="text-[1.3rem] font-extrabold tracking-tight">{say('Why the figures can be trusted')}</h2>
            </div>
            <ol className="px-5 py-4 [counter-reset:rule]">
              {[
                [say('The server counts'), say('the app has no arithmetic «of its own» on the client, so the phone and the web do not argue about a figure.')],
                [say('An estimate is not mixed with a fact'), say('a forecast is always drawn dashed and labelled «usually». What happened is solid.')],
                [say('Zero is an answer'), say('«zero tips» and «not told» are different things, and the app does not mix them up.')],
                [say('The past is not rewritten'), say('a rate change works forward; August as it was stays August.')],
                [say('Privacy by construction'), say('the wage does not reach colleagues, the bank token does not reach the server, a private note does not reach the CV.')],
                [say('Everything can be taken away'), say('a full export in one click: JSON, CSV, zip. What you cannot take away, you do not own.')],
              ].map(([title, text]) => (
                <li key={title} className="flex gap-3 border-b border-border py-3 last:border-0 [counter-increment:rule]">
                  <span className="font-mono text-[0.85rem] font-bold tabular text-(--accent-read) before:content-[counter(rule,decimal-leading-zero)]" />
                  <p className="text-[0.92rem]">
                    <b>{title}</b> <span className="text-muted">— {text}</span>
                  </p>
                </li>
              ))}
            </ol>
          </div>
        </section>

        {/* ==== Numbers ==== */}
        <section className="reveal mb-16 grid grid-cols-2 gap-3 text-center md:grid-cols-4">
          {[
            { value: '1 400+', label: say('automated tests hold every figure') },
            { value: '×1', label: say('tap to mark a shift') },
            { value: String(GIG_CATEGORIES.length), label: say('hospitality roles on the board') },
            { value: '3', label: say('languages: Russian, Ukrainian, English') },
          ].map((stat) => (
            <div key={stat.label} className="card !p-4">
              <p className="text-[1.7rem] font-extrabold tabular text-(--accent-read)">{stat.value}</p>
              <p className="text-[0.82rem] text-muted">{stat.label}</p>
            </div>
          ))}
        </section>

        <p className="reveal -mt-10 mb-16 text-center">
          <Link href="/roadmap" className="text-[0.88rem] font-semibold text-(--accent-read)">
            {say('Open development: follow the progress by task →')}
          </Link>
        </p>

        {/* ==== Screens ==== */}
        <section className="grid gap-4 pb-16 md:grid-cols-2">
          {[
            { file: 'stats', title: say('Statistics you want to open'), text: say('Forecast, goal, «what if» and the month at a glance.') },
            { file: 'gigs', title: say('Gigs as a calendar'), text: say('Every day shows how many shifts are looking for people and how much they pay together.') },
          ].map((shot) => (
            <figure key={shot.file} className="reveal">
              <div className="card overflow-hidden !p-1.5">
                {/* Far below the first screen, so fetched only on the way
                    there, and no sooner than the fonts and scripts the first
                    screen waits on. Two widths of WebP (web/e2e/landing-shots
                    bakes them); the size given up front keeps the page from
                    jumping when one arrives. */}
                {/* Already sized and cut into widths by hand; next/image would add
                    its script to the landing and change nothing in the export. */}
                {/* eslint-disable-next-line @next/next/no-img-element */}
                <img
                  src={`/landing/${shot.file}-1080.webp`}
                  srcSet={`/landing/${shot.file}-720.webp 720w, /landing/${shot.file}-1080.webp 1080w`}
                  sizes="(min-width: 768px) 50vw, 100vw"
                  width={1080}
                  height={566}
                  loading="lazy"
                  decoding="async"
                  alt={shot.title}
                  className="h-auto w-full rounded-[calc(var(--radius)-2px)]"
                />
              </div>
              <figcaption className="mt-2 px-1">
                <b className="text-[0.95rem]">{shot.title}</b>
                <p className="text-[0.85rem] text-muted">{shot.text}</p>
              </figcaption>
            </figure>
          ))}
        </section>

        {/* ==== Mobile ==== */}
        <section className="reveal mb-16 overflow-hidden rounded-[calc(var(--radius)*1.6)] border border-border bg-surface">
          <div className="grid items-center gap-6 p-6 md:grid-cols-[1fr_auto] md:p-10">
            <div>
              <p className="mb-1 text-[0.78rem] font-bold uppercase tracking-wide text-(--accent-read)">{say('iOS and Android')}</p>
              <h2 className="mb-2 text-balance text-[1.6rem] font-extrabold leading-tight">
                {say('The app is already in development — your shifts, money and team, in Russian and Ukrainian')}
              </h2>
              <p className="mb-4 max-w-md text-muted">
                {say(
                  'Home screen widgets, a live shift on the lock screen, autostart on a schedule, dictating takings by voice and Face ID sign-in.',
                )}
              </p>
              <div className="flex flex-wrap gap-2.5">
                <StoreBadge kind="apple" />
                <StoreBadge kind="play" />
              </div>
            </div>
            <div className="mx-auto w-[13.5rem] flex-none">
              <div className="rounded-[2.2rem] border-[6px] border-ink/85 bg-ink/85 shadow-(--shadow-lg)">
                {/* Already sized and cut into widths by hand; next/image would add
                    its script to the landing and change nothing in the export. */}
                {/* eslint-disable-next-line @next/next/no-img-element */}
                <img
                  src="/landing/mobile-648.webp"
                  srcSet="/landing/mobile-432.webp 432w, /landing/mobile-648.webp 648w"
                  sizes="13.5rem"
                  width={648}
                  height={1409}
                  loading="lazy"
                  decoding="async"
                  alt={say('Shifter on an iPhone')}
                  className="h-auto w-full rounded-[1.85rem]"
                />
              </div>
            </div>
          </div>
        </section>

        {/* ==== What's new ==== */}
        <section className="reveal mb-16">
          <div className="mb-3 flex items-baseline justify-between">
            <h2 className="text-[1.4rem] font-extrabold tracking-tight">{say('What is new')}</h2>
            <Link href="/whats-new" className="text-[0.85rem] font-semibold text-(--accent-read)">
              {say('the whole history →')}
            </Link>
          </div>
          <div className="grid grid-cols-1 gap-3 md:grid-cols-2 lg:grid-cols-4">
            {[
              { icon: '👥', date: say('December 2026'), title: say('Teams, run properly'), text: say('Remove a member, rename the team, hand it over or tie it to a place. An invite code lasts a week, and joining can wait for approval.') },
              { icon: '🗓️', date: say('November 2026'), title: say('Schedule by link'), text: say('A month for the whole crew, people without accounts included: one link in the chat opens it without signing up.') },
              { icon: '🧩', date: say('November 2026'), title: say('«Fill the month»'), text: say('Positions, opening hours and usual days — by weekday or 2/2 — and the month fills itself in one press.') },
              { icon: '⏰', date: say('November 2026'), title: say('Shift hours by weekday'), text: say('A template keeps other hours on Fridays, and the shift opens and closes itself on schedule.') },
            ].map((item) => (
              <article key={item.title} className="card lift p-4">
                <p className="mb-1 flex items-center justify-between text-[0.72rem] font-bold uppercase tracking-wide text-faint">
                  <span className="text-[1.1rem]">{item.icon}</span>
                  {item.date}
                </p>
                <h3 className="mb-1 text-[0.95rem] font-bold">{item.title}</h3>
                <p className="text-[0.85rem] text-muted">{item.text}</p>
              </article>
            ))}
          </div>
        </section>

        {/* ==== FAQ ==== */}
        <section className="reveal mx-auto mb-16 max-w-2xl">
          <h2 className="mb-3 text-center text-[1.4rem] font-extrabold tracking-tight">{say('The short of it')}</h2>
          {[
            { q: say('Is it free?'), a: say('Yes. Sign-up in a minute, no card needed, every feature open.') },
            { q: say('Will the team see my money?'), a: say('No. In the shared rota colleagues see only who works and when. Earnings are visible only to those who switched on «share» themselves.') },
            { q: say('Does the bank see my token?'), a: say('The statement goes from your browser straight to monobank. The token is kept only on the device — it is never sent to the Shifter server at all.') },
            { q: say('What if I have a photo of the rota from the work chat?'), a: say('Send it to the import — Shifter reads the picture and places the shifts by day itself.') },
            { q: say('Can I take my data away?'), a: say('In one click: a full export to ZIP (JSON + CSV) and a calendar subscription for Google/Apple Calendar.') },
            { q: say('How does the board pass on my contacts?'), a: say("Only on your «I'll come»: the reply carries exactly what you entered at that moment. The profile stays closed.") },
            { q: say('I have several jobs with different rates'), a: say("Each shift template carries its own rate, overtime and the place's rules. The calendar mixes them correctly, the statistics break them down by place.") },
            { q: say('Are overtime and nights counted?'), a: say('The weekly hours threshold and the multiplier are set on the place; the actual hours of shifts count in the pay.') },
            { q: say('Does it work on a phone?'), a: say('The web lives well on a phone already (you can «Add to Home Screen»), and a native app for iOS and Android is in development.') },
          ].map((item) => (
            <details key={item.q} className="card mb-2 !p-0">
              <summary className="cursor-pointer list-none px-4 py-3 text-[0.95rem] font-bold marker:hidden">
                {item.q}
              </summary>
              <p className="px-4 pb-3 text-[0.9rem] text-muted">{item.a}</p>
            </details>
          ))}
        </section>

        {/* ==== Final CTA ==== */}
        <section className="reveal mb-6 rounded-[calc(var(--radius)*1.6)] bg-(--accent) p-8 text-center text-(--accent-ink) md:p-12">
          <h2 className="mx-auto max-w-xl text-balance text-[1.7rem] font-extrabold leading-tight">
            {say('The first shift in the calendar — in a minute')}
          </h2>
          <p className="mx-auto mt-2 max-w-md text-(--accent-ink)/85">
            {say('Free. No card. One shift template — and from then on everything counts itself.')}
          </p>
          <Link
            href="/register"
            className="mt-6 inline-block rounded-(--radius) bg-white px-7 py-3 font-bold text-(--accent-read) transition-transform hover:scale-[1.03]"
          >
            {say('Create an account')}
          </Link>
        </section>

        {/* ==== Contacts ==== */}
        <section id="contacts" className="reveal mb-16">
          <div
            className="overflow-hidden rounded-[calc(var(--radius)*1.6)] p-6 md:p-10"
            style={{ background: NIGHT.bg, color: NIGHT.ink }}
          >
            <p className="font-mono text-[0.72rem] font-bold uppercase tracking-[0.14em]" style={{ color: NIGHT.faint }}>
              {say('After the shift · get in touch')}
            </p>
            <h2 className="mt-1 text-[1.5rem] font-extrabold tracking-tight">{say('We are around, like a bar after closing')}</h2>
            <p className="mt-1 max-w-lg text-[0.92rem]" style={{ color: NIGHT.muted }}>
              {say('A question, a bug, an idea or «make it for our kitchen» — write any way you like, a person answers.')}
            </p>

            <div className="mt-5 grid grid-cols-1 gap-3 sm:grid-cols-3">
              {CONTACTS.map((entry) => (
                <ContactCard key={entry.label} entry={entry} />
              ))}
            </div>
          </div>
        </section>
      </main>

      <footer className="border-t border-border py-8 text-center text-[0.8rem] text-muted">
        <p className="mb-2 flex flex-wrap items-center justify-center gap-4">
          <Link href="/login" className="font-semibold text-(--accent-read)">{say('Sign in')}</Link>
          <Link href="/whats-new" className="font-semibold text-(--accent-read)">{say('What is new')}</Link>
          <Link href="/roadmap" className="font-semibold text-(--accent-read)">{say('Roadmap')}</Link>
          <Link href="/status" className="font-semibold text-(--accent-read)">{say('Status')}</Link>
          <a href="#contacts" className="font-semibold text-(--accent-read)">{say('Contacts')}</a>
          <a href="#top" className="font-semibold text-(--accent-read)">{say('Back to top ↑')}</a>
        </p>
        <LanguageSwitch lang={lang} className="mb-2 flex justify-center" />
        <span className="font-bold text-ink">Shifter</span> · {say('shifts, money and the team — under control')} · www.shifter.ink
      </footer>
    </div>
  );
}

/** The contact rows. */
const CONTACTS: { icon: string; label: string; hint: string; value: string | null; href: string | null }[] = [
  { icon: '✉️', label: 'Mail', hint: 'for long questions', value: null, href: null },
  { icon: '📨', label: 'Telegram', hint: 'the fastest', value: null, href: null },
  { icon: '📸', label: 'Instagram', hint: 'news and backstage', value: null, href: null },
];

function ContactCard({ entry }: { entry: (typeof CONTACTS)[number] }) {
  const { say } = useSay();
  const body = (
    <>
      <span className="text-[1.4rem]" aria-hidden>{entry.icon}</span>
      <span className="min-w-0">
        <span className="block text-[0.95rem] font-bold">{say(entry.label)}</span>
        <span className="block truncate text-[0.8rem]" style={{ color: NIGHT.muted }}>
          {entry.value ?? say(entry.hint)}
        </span>
      </span>
      {entry.value === null && (
        <span
          className="ml-auto rounded-full px-2 py-0.5 font-mono text-[0.68rem] font-bold uppercase"
          style={{ background: 'rgb(240 239 247 / 10%)', color: NIGHT.muted }}
        >
          {say('soon')}
        </span>
      )}
    </>
  );

  const className = 'flex items-center gap-3 rounded-(--radius) border p-4 transition-colors';
  const style = { borderColor: NIGHT.line, background: 'rgb(240 239 247 / 4%)' } as React.CSSProperties;

  return entry.href !== null ? (
    <a href={entry.href} className={`${className} hover:bg-white/10`} style={style}>
      {body}
    </a>
  ) : (
    <div className={className} style={style}>
      {body}
    </div>
  );
}

/** Store badges in the native dark style. */
function StoreBadge({ kind }: { kind: 'apple' | 'play' }) {
  const { say } = useSay();

  return (
    <span
      className="inline-flex h-12 min-w-40 cursor-default select-none items-center gap-2.5 rounded-[12px] bg-ink px-4 text-left text-(--bg) opacity-90"
      title={say('In development')}
    >
      {kind === 'apple' ? (
        <svg viewBox="0 0 24 24" width="22" height="22" fill="currentColor" aria-hidden>
          <path d="M17.05 12.54c-.03-2.89 2.36-4.27 2.47-4.34-1.35-1.97-3.44-2.24-4.18-2.27-1.78-.18-3.47 1.05-4.37 1.05-.9 0-2.29-1.02-3.77-1-1.94.03-3.72 1.13-4.72 2.86-2.01 3.49-.51 8.66 1.45 11.49.96 1.39 2.1 2.94 3.6 2.88 1.45-.06 1.99-.93 3.74-.93s2.24.93 3.77.9c1.56-.03 2.54-1.41 3.49-2.8 1.1-1.61 1.55-3.17 1.58-3.25-.04-.02-3.03-1.16-3.06-4.59zM14.16 4.06c.8-.97 1.34-2.32 1.19-3.66-1.15.05-2.55.77-3.38 1.74-.74.85-1.39 2.22-1.22 3.53 1.29.1 2.6-.65 3.41-1.61z" />
        </svg>
      ) : (
        <svg viewBox="0 0 24 24" width="20" height="20" fill="currentColor" aria-hidden>
          <path d="M3.6 1.8c-.36.38-.57.96-.57 1.72v17c0 .76.21 1.34.57 1.71l.09.08 9.53-9.52v-.22L3.69 1.72l-.09.08z" />
          <path d="M16.4 15.96l-3.18-3.18v-.22l3.18-3.18.07.04 3.77 2.14c1.08.61 1.08 1.61 0 2.22l-3.77 2.14-.07.04z" opacity=".8" />
          <path d="M16.47 15.92L13.22 12.67 3.6 22.3c.36.37 .94.42 1.6.05l11.27-6.43z" opacity=".6" />
          <path d="M16.47 8.42L5.2 1.99c-.66-.37-1.24-.32-1.6.05l9.62 9.63 3.25-3.25z" opacity=".7" />
        </svg>
      )}
      <span className="leading-tight">
        <span className="block text-[0.62rem] uppercase tracking-wide opacity-75">{say('Coming to')}</span>
        <span className="block text-[0.98rem] font-bold">{kind === 'apple' ? 'App Store' : 'Google Play'}</span>
      </span>
    </span>
  );
}

/** Each language named in itself, as a switch between languages has to be read by somebody who does not read the other. */
const ENDONYMS: Record<LandingLang, string> = { ru: 'Рус', uk: 'Укр' };

/** The two languages of the landing, each a plain link to its own address; the one picked is remembered. */
function LanguageSwitch({ lang, className }: { lang: LandingLang; className: string }) {
  const { say } = useSay();

  return (
    <span role="group" aria-label={say('Language')} className={`items-center gap-0.5 text-[0.85rem] ${className}`}>
      {(['ru', 'uk'] as const).map((each) => (
        <a
          key={each}
          href={LANDING_PATHS[each]}
          hrefLang={each}
          lang={each}
          aria-current={each === lang ? 'page' : undefined}
          className={`rounded-(--radius) px-2 py-1 font-semibold ${each === lang ? 'text-ink' : 'text-muted hover:text-ink'}`}
          onClick={() => remember(each)}
        >
          {ENDONYMS[each]}
        </a>
      ))}
    </span>
  );
}
