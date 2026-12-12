'use client';

import Link from 'next/link';
import { usePathname, useRouter } from 'next/navigation';
import { useEffect, useMemo, useRef, useState } from 'react';

import { onSessionChange, readSession, sessionAccount } from '@/lib/api/http';
import { useEscape } from '@/lib/a11y';
import { clientHeaders } from '@/lib/build';
import { loginFor } from '@/lib/auth/return-url';
import { useI18n } from '@/lib/i18n';
import { useSettings } from '@/lib/settings/store';
import { flushOffline, loadCatalogues, useCalendar } from '@/lib/store/calendar';
import { PointerFx, PressRipple, RevealObserver } from '@/lib/fx';
import { Toasts, pushToast } from '@/lib/toast';
import { keepPush, pushRefusalKnown } from '@/lib/push';
import { useAutoClock } from '@/lib/live/use-auto-clock';
import { useUnlockCheck } from '@/components/achievements/badges';
import { CommandPalette, PALETTE_OPEN_EVENT } from '@/components/command/palette';
import { LiveBar } from '@/components/live/live-bar';
import { ShiftDoneOverlay } from '@/components/live/shift-done';
import { FeatureTour } from '@/components/tour/tour';
import { Icon } from '@/components/ui/icon';
import { Avatar } from '@/components/ui/avatar';
import { Profile, accountApi } from '@/lib/api/auth';
import { LiveTitle } from '@/components/layout/live-title';
import { SignOutQuestion, signOut } from '@/components/layout/sign-out';
import { MoreList, useMore } from '@/components/layout/more';
import { PRIMARY, SERVICE, inMore, isHere } from '@/components/layout/nav';
import { PageBoundary } from '@/components/layout/page-boundary';
import { SkeletonRows } from '@/components/ui/skeleton';

/** Whether this page load has asked the server about the browser's push subscription. The shell remounts with every page, and once is enough. */
let pushAsked = false;

/** The signed-in frame: one sticky top bar on wide screens, a tab bar on narrow ones, and the client-side guard… */
export function Shell({ children }: { children: React.ReactNode }) {
  const router = useRouter();
  const pathname = usePathname();
  const { t } = useI18n();
  const settings = useSettings((state) => state.settings);
  const update = useSettings((state) => state.update);
  const pendingOffline = useCalendar((state) => state.pendingOffline);
  const [ready, setReady] = useState(false);
  const [menuOpen, setMenuOpen] = useState(false);
  useEscape(menuOpen, () => setMenuOpen(false));
  const [face, setFace] = useState<Profile | null>(null);

  /** One integer, so decisions about what to build next stop being guesses. */
  useEffect(() => {
    const screen = pathname.split('/')[1] || 'calendar';

    void fetch('/shifter/v1/status/seen', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', ...clientHeaders() },
      body: JSON.stringify({ screen }),
    }).catch(() => undefined);
  }, [pathname]);

  useEffect(() => {
    void accountApi.get().then(setFace).catch(() => undefined);
  }, []);

  // The guard: no session, no page. Client-side, because the export is static.
  useEffect(() => {
    const check = () => {
      if (readSession() === null) {
        router.replace(loginFor(pathname, window.location.search));
      } else {
        setReady(true);
      }
    };

    check();

    return onSessionChange(check);
  }, [router, pathname]);

  // Another tab signed out, or in as somebody else. Everything this one holds
  // is the last person's, and a day saved from it now would be filed under
  // the next: it starts over as whoever is signed in.
  useEffect(() => {
    const account = sessionAccount();
    const changed = (event: StorageEvent) => {
      if (event.key !== null && event.key !== 'shifter.session') return;
      if (sessionAccount() !== account) location.reload();
    };

    addEventListener('storage', changed);

    return () => removeEventListener('storage', changed);
  }, []);

  useUnlockCheck(t);
  useAutoClock(ready);

  // Shift templates power the palette and the live bar on every page.
  useEffect(() => {
    if (ready) void loadCatalogues();
  }, [ready]);

  // A subscription the server dropped is taken out again, quietly; one it
  // refuses is said out loud, since nothing else would ever show it.
  useEffect(() => {
    if (!ready || pushAsked) return;

    pushAsked = true;

    const toldBefore = pushRefusalKnown();

    void keepPush(useSettings.getState().settings)
      .then((state) => {
        if (state !== 'refused' || toldBefore) return;

        pushToast({
          icon: '🔕',
          title: t('Notifications are not reaching this browser'),
          text: t('The server did not accept notifications for this browser, so reminders will not arrive here.'),
        });
      })
      .catch(() => {
        // No network, or no answer: asked again on the next page.
        pushAsked = false;
      });
    // Asked once a page, when it is ready: `t` is a new function on every
    // render, and after a failed ask (`pushAsked` back to false) following it
    // would ask the server again on each one.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [ready]);

  // Whatever the offline queue holds goes out as soon as a connection returns.
  useEffect(() => {
    void flushOffline();

    const flush = () => void flushOffline();

    addEventListener('online', flush);

    return () => removeEventListener('online', flush);
  }, []);

  // Said out loud, in the outbox's own words: the basement has no bars, the
  // app keeps working, and nothing typed is lost.
  const [offline, setOffline] = useState(false);

  useEffect(() => {
    setOffline(!navigator.onLine);

    const down = () => setOffline(true);
    const up = () => setOffline(false);

    addEventListener('offline', down);
    addEventListener('online', up);

    return () => {
      removeEventListener('offline', down);
      removeEventListener('online', up);
    };
  }, []);

  if (!ready) return <ShellSkeleton />;

  const logout = () => void signOut('here');

  return (
    <div className="min-h-dvh">
      <LiveTitle />
      <SignOutQuestion />

      {/* Above the chrome and not dismissable, because the one thing this account must never do is let somebody spend… */}
      {face?.is_demo === true && (
        <div className="flex flex-wrap items-center justify-center gap-x-3 gap-y-1 bg-(--warn-soft) px-3 py-1.5 text-center text-[0.82rem] text-warn-read">
          <span>
            <b>{t('This is an example.')}</b>{' '}
            {t('The work in it is invented, and the account disappears in two days.')}
          </span>
          <button
            type="button"
            className="font-semibold underline underline-offset-2"
            onClick={logout}
          >
            {t('Leave the example')}
          </button>
        </div>
      )}

      <header className="app-chrome sticky top-0 z-40 border-b border-border bg-(--surface)/85 backdrop-blur-md">
        <div className="mx-auto flex h-14 max-w-[1440px] items-center gap-1 px-3 sm:px-5">
          <Link href="/dashboard" className="mr-2 flex items-center gap-2 font-bold tracking-tight">
            <span
              className="grid h-7 w-7 place-items-center rounded-lg text-[0.95rem]"
              style={{ background: 'var(--accent)', color: 'var(--accent-ink)' }}
            >
              S
            </span>
            <span className="hidden text-[1.05rem] sm:inline">Shifter</span>
          </Link>

          <DesktopNav pathname={pathname} />

          <div className="ml-auto flex flex-none items-center gap-1">
            <LiveBar />
            {/* Losing the network and getting it back changes nothing a
                screen reader would notice: no focus moves, no page loads. */}
            <span className="sr-only" role="status">
              {offline ? t('offline') : ''}
            </span>
            {offline && (
              <span className="chip chip-warn" title={t('Changes will be sent when the network returns')}>
                {t('offline')}
              </span>
            )}
            {pendingOffline > 0 && (
              <button
                type="button"
                className="chip chip-warn"
                onClick={() => void flushOffline({ byHand: true })}
                title={t('days waiting to sync')}
              >
                <Icon name="repeat" size={12} />
                {pendingOffline}
              </button>
            )}

            <button
              type="button"
              className="btn btn-quiet btn-sm"
              aria-label={t('Command palette')}
              data-tour="palette"
              title="⌘K"
              onClick={() => dispatchEvent(new CustomEvent(PALETTE_OPEN_EVENT))}
            >
              <Icon name="search" size={16} />
              <kbd className="hidden rounded border border-border px-1 text-[0.62rem] text-muted lg:inline">⌘K</kbd>
            </button>

            <button
              type="button"
              className="btn btn-quiet btn-sm"
              aria-label={t('Hide amounts')}
              onClick={() => update('hideAmounts', !settings.hideAmounts)}
            >
              <Icon name={settings.hideAmounts ? 'eye-off' : 'eye'} size={16} />
            </button>

            <div className="relative">
              <button
                type="button"
                className="btn btn-quiet btn-sm"
                aria-label={t('Account')}
                onClick={() => setMenuOpen((open) => !open)}
              >
                {face !== null && face.avatar_kind !== null ? (
                  <Avatar kind={face.avatar_kind} data={face.avatar_data} name={face.first_name} size={22} />
                ) : (
                  <Icon name="user" size={16} />
                )}
              </button>

              {menuOpen && (
                <>
                  <div className="fixed inset-0 z-40" onClick={() => setMenuOpen(false)} />
                  <div className="card absolute right-0 z-50 mt-1.5 w-52 overflow-hidden py-1 shadow-(--shadow-lg)">
                    {SERVICE.items.map((item) => (
                      <Link
                        key={item.href}
                        href={item.href}
                        className="flex items-center gap-2.5 px-3.5 py-2 text-[0.88rem] hover:bg-surface-2"
                        onClick={() => setMenuOpen(false)}
                      >
                        <Icon name={item.icon} size={15} className="text-muted" />
                        {t(item.label)}
                      </Link>
                    ))}
                    <button
                      type="button"
                      className="flex w-full items-center gap-2.5 px-3.5 py-2 text-left text-[0.88rem] text-danger-read hover:bg-surface-2"
                      onClick={logout}
                    >
                      <Icon name="logout" size={15} />
                      {t('Sign out')}
                    </button>
                  </div>
                </>
              )}
            </div>
          </div>
        </div>
      </header>

      <main className="mx-auto max-w-[1440px] px-3 pb-24 pt-4 sm:px-5 md:pb-8">
        <PageBoundary resetKey={pathname}>{children}</PageBoundary>
      </main>

      <CommandPalette />
      <ShiftDoneOverlay />
      <FeatureTour />
      <Toasts />
      <PointerFx />
      <PressRipple />
      <RevealObserver />

      <TabBar pathname={pathname} />
    </div>
  );
}

/**
 * The frame before the session is checked: the bars where they will stand and
 * the page as quiet blocks. It is what the build writes into every private
 * page's HTML, so the first thing a phone shows is the app's shape rather
 * than a white screen. No words and no figures: it is shown before anybody's
 * language or data is known, to every reader alike.
 */
function ShellSkeleton() {
  return (
    <div className="min-h-dvh" data-wordless="">
      <header className="app-chrome sticky top-0 z-40 border-b border-border bg-(--surface)/85 backdrop-blur-md">
        <div className="mx-auto flex h-14 max-w-[1440px] items-center gap-1 px-3 sm:px-5">
          <span
            aria-hidden="true"
            className="mr-2 grid h-7 w-7 place-items-center rounded-lg text-[0.95rem] font-bold"
            style={{ background: 'var(--accent)', color: 'var(--accent-ink)' }}
          >
            S
          </span>
        </div>
      </header>

      <main className="mx-auto max-w-[1440px] px-3 pb-24 pt-4 sm:px-5 md:pb-8">
        <SkeletonRows rows={4} height="5.5rem" />
      </main>

      <div
        aria-hidden="true"
        className="fixed inset-x-0 bottom-0 z-40 h-[calc(3.6rem+env(safe-area-inset-bottom))] border-t border-border bg-(--surface)/92 md:hidden"
      />
    </div>
  );
}

/**
 * Narrow screens: the four destinations and «More» as a thumb-height tab bar.
 *
 * Five cells and no more, so each is at least 64px wide on a 320px phone. A
 * label stays on one line and gives up its last letters before it would wrap
 * or push the bar past the edge, which is what nine of them used to do.
 */
function TabBar({ pathname }: { pathname: string }) {
  const { t } = useI18n();
  const bar = useRef<HTMLElement>(null);
  const sheet = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const { open, toggle, close } = useMore(pathname, useMemo(() => [bar, sheet], []), button);

  const cell = 'flex min-w-0 flex-1 flex-col items-center gap-0.5 px-0.5 py-2 text-[0.75rem] font-medium leading-tight tracking-tight';
  const tone = (active: boolean) => (active ? 'text-(--accent-read)' : 'text-muted');
  const elsewhere = inMore(pathname);

  return (
    <>
      <nav
        ref={bar}
        aria-label={t('Tab bar')}
        className="fixed inset-x-0 bottom-0 z-40 flex border-t border-border bg-(--surface)/92 pb-[env(safe-area-inset-bottom)] backdrop-blur-md md:hidden"
      >
        {PRIMARY.map((item) => {
          const active = isHere(pathname, item.href);

          return (
            <Link
              key={item.href}
              href={item.href}
              aria-current={active ? 'page' : undefined}
              className={`${cell} ${tone(active)}`}
            >
              <Icon name={item.icon} size={19} />
              <span className="max-w-full truncate">{t(item.label)}</span>
            </Link>
          );
        })}

        <button
          ref={button}
          type="button"
          aria-expanded={open}
          aria-controls="more-sheet"
          className={`${cell} ${tone(open || elsewhere)}`}
          onClick={toggle}
        >
          <Icon name="menu" size={19} />
          <span className="max-w-full truncate">{t('More')}</span>
        </button>
      </nav>

      {/* After the bar, so the next Tab from «More» lands in it; placed above the bar all the same. */}
      {open && (
        <div
          ref={sheet}
          id="more-sheet"
          className="card fixed inset-x-2 bottom-[calc(4.25rem+env(safe-area-inset-bottom))] z-50 max-h-[70dvh] overflow-y-auto py-1 shadow-(--shadow-lg) md:hidden"
        >
          <MoreList pathname={pathname} onPick={close} />
        </div>
      )}
    </>
  );
}

/**
 * The header's nav, with a pill that slides between items instead of
 * teleporting — measured with the real boxes, since labels differ in width.
 *
 * The same four destinations as the tab bar and the same «More», now a
 * dropdown. Labels never wrap: a wrapped label made the pill taller than the
 * header itself, and nine of them made the header wider than the window up to
 * about 1180px, pushing search and the account menu out of it.
 */
function DesktopNav({ pathname }: { pathname: string }) {
  const { t } = useI18n();
  const host = useRef<HTMLElement>(null);
  const pill = useRef<HTMLSpanElement>(null);
  const menu = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const { open, toggle, close } = useMore(pathname, useMemo(() => [menu], []), button);
  const elsewhere = inMore(pathname);

  useEffect(() => {
    const place = () => {
      const nav = host.current;
      const marker = pill.current;

      if (nav === null || marker === null) return;

      const active = nav.querySelector<HTMLElement>('[data-active="true"]');

      if (active === null) {
        marker.style.opacity = '0';

        return;
      }

      const navBox = nav.getBoundingClientRect();
      const box = active.getBoundingClientRect();

      marker.style.opacity = '1';
      marker.style.width = `${box.width}px`;
      marker.style.transform = `translateX(${box.left - navBox.left}px)`;
    };

    place();
    addEventListener('resize', place);

    // Fonts settling shifts widths a few pixels; re-measure once they load.
    void document.fonts?.ready.then(place);

    return () => removeEventListener('resize', place);
  }, [pathname]);

  const item = 'relative z-10 flex items-center gap-1.5 whitespace-nowrap rounded-full px-3 py-1.5 text-[0.85rem] font-medium transition-colors';
  const tone = (active: boolean) => (active ? 'text-(--accent-ink)' : 'text-muted hover:text-ink');

  return (
    <nav ref={host} aria-label={t('Main sections')} className="relative hidden flex-none items-center gap-0.5 md:flex">
      <span ref={pill} className="nav-pill" style={{ opacity: 0 }} aria-hidden="true" />
      {PRIMARY.map((entry) => {
        const active = isHere(pathname, entry.href);

        return (
          <Link
            key={entry.href}
            href={entry.href}
            data-active={active}
            aria-current={active ? 'page' : undefined}
            className={`${item} ${tone(active)}`}
          >
            <Icon name={entry.icon} size={15} />
            {t(entry.label)}
          </Link>
        );
      })}

      <div ref={menu} className="relative">
        <button
          ref={button}
          type="button"
          data-active={elsewhere}
          aria-expanded={open}
          aria-controls="more-menu"
          className={`${item} ${tone(elsewhere)}`}
          onClick={toggle}
        >
          <Icon name="menu" size={15} />
          {t('More')}
        </button>

        {open && (
          <div
            id="more-menu"
            className="card absolute right-0 z-50 mt-1.5 max-h-[calc(100dvh-5rem)] w-64 overflow-y-auto py-1 shadow-(--shadow-lg)"
          >
            <MoreList pathname={pathname} onPick={close} />
          </div>
        )}
      </div>
    </nav>
  );
}
