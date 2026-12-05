'use client';

import Link from 'next/link';
import { usePathname, useRouter } from 'next/navigation';
import { useEffect, useRef, useState } from 'react';

import { onSessionChange, readSession, sessionAccount } from '@/lib/api/http';
import { useEscape } from '@/lib/a11y';
import { loginFor } from '@/lib/auth/return-url';
import { useI18n } from '@/lib/i18n';
import { useSettings } from '@/lib/settings/store';
import { flushOffline, loadCatalogues, useCalendar } from '@/lib/store/calendar';
import { PointerFx, PressRipple, RevealObserver } from '@/lib/fx';
import { Toasts } from '@/lib/toast';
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

const NAV: { href: string; label: string; icon: string }[] = [
  { href: '/dashboard', label: 'Calendar', icon: 'calendar' },
  { href: '/schedule', label: 'Schedule', icon: 'users' },
  { href: '/gigs', label: 'Gigs', icon: 'spark' },
  { href: '/payouts', label: 'Payouts', icon: 'wallet' },
  { href: '/bank', label: 'Bank', icon: 'coins' },
  { href: '/stats', label: 'Statistics', icon: 'chart' },
  { href: '/assistant', label: 'Assistant', icon: 'note' },
  { href: '/wrapped', label: 'Your year', icon: 'trophy' },
  { href: '/cv', label: 'Your record', icon: 'user' },
];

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
      headers: { 'Content-Type': 'application/json' },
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

  if (!ready) return null;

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

          <div className="ml-auto flex items-center gap-1">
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
                    {[
                      { href: '/account', label: 'Account', icon: 'user' },
                      { href: '/roster', label: 'Schedule for a team', icon: 'users' },
                      { href: '/webhooks', label: 'Webhooks', icon: 'swap' },
                      { href: '/whats-new', label: 'What’s new', icon: 'spark' },
                    ].map((item) => (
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

      <main className="mx-auto max-w-[1440px] px-3 pb-24 pt-4 sm:px-5 md:pb-8">{children}</main>

      <CommandPalette />
      <ShiftDoneOverlay />
      <FeatureTour />
      <Toasts />
      <PointerFx />
      <PressRipple />
      <RevealObserver />

      {/* Narrow screens: the five destinations as a thumb-height tab bar. */}
      <nav className="fixed inset-x-0 bottom-0 z-40 flex border-t border-border bg-(--surface)/92 backdrop-blur-md md:hidden">
        {NAV.map((item) => {
          const active = pathname.startsWith(item.href);

          return (
            <Link
              key={item.href}
              href={item.href}
              className={`flex flex-1 flex-col items-center gap-0.5 py-2 text-[0.62rem] font-medium ${
                active ? 'text-(--accent-read)' : 'text-muted'
              }`}
            >
              <Icon name={item.icon} size={19} />
              {t(item.label)}
            </Link>
          );
        })}
      </nav>
    </div>
  );
}

/** The desktop nav with a pill that slides between items instead of teleporting — measured with… */
function DesktopNav({ pathname }: { pathname: string }) {
  const { t } = useI18n();
  const host = useRef<HTMLElement>(null);
  const pill = useRef<HTMLSpanElement>(null);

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

  return (
    <nav ref={host} className="relative hidden items-center gap-0.5 md:flex">
      <span ref={pill} className="nav-pill" style={{ opacity: 0 }} aria-hidden="true" />
      {NAV.map((item) => {
        const active = pathname.startsWith(item.href);

        return (
          <Link
            key={item.href}
            href={item.href}
            data-active={active}
            className={`relative z-10 flex items-center gap-1.5 rounded-full px-3 py-1.5 text-[0.85rem] font-medium transition-colors ${
              active ? 'text-(--accent-ink)' : 'text-muted hover:text-ink'
            }`}
          >
            <Icon name={item.icon} size={15} />
            {t(item.label)}
          </Link>
        );
      })}
    </nav>
  );
}
