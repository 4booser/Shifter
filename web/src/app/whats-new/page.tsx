'use client';

import Link from 'next/link';
import { useSyncExternalStore } from 'react';

import { onSessionChange, readSession } from '@/lib/api/http';
import { stagger, useReveal } from '@/lib/fx';
import { useI18n } from '@/lib/i18n';
import { useTitle } from '@/lib/use-title';
import { Shell } from '@/components/layout/shell';
import { RELEASES } from '@/components/whats-new/releases';

/** Whether somebody is signed in on this device; nobody, as far as the build is concerned. */
const signedIn = () => readSession() !== null;

/**
 * Inside the app for somebody signed in, and a page of its own for everybody
 * else: the landing links here, and the landing is only ever seen by somebody
 * who is not signed in, who used to be sent to the sign-in form instead.
 */
export default function WhatsNewPage() {
  const inside = useSyncExternalStore(onSessionChange, signedIn, () => false);

  return inside ? (
    <Shell>
      <WhatsNew />
    </Shell>
  ) : (
    <OutsideFrame>
      <WhatsNew />
    </OutsideFrame>
  );
}

/** The frame of the pages a stranger opens, like /status: the way home, and the way in. */
function OutsideFrame({ children }: { children: React.ReactNode }) {
  const { t } = useI18n();
  // The app's frame lets the entries in as they arrive; out here nothing
  // else would, and they would stay unseen.
  const revealHost = useReveal<HTMLDivElement>();

  return (
    <div ref={revealHost} className="min-h-dvh bg-(--bg) text-ink">
      <header className="border-b border-border">
        <div className="mx-auto flex max-w-2xl items-center gap-3 px-4 py-3">
          {/* A whole page load, as from /status: the landing's own script sends a reader on to their language. */}
          <a href="/" className="flex items-center gap-2 text-[1.05rem] font-extrabold tracking-tight">
            <span className="grid h-8 w-8 place-items-center rounded-[10px] bg-(--accent) text-(--accent-ink)">S</span>
            Shifter
          </a>
          <Link href="/roadmap" className="ml-auto text-[0.85rem] font-semibold text-(--accent-read)">
            {t('Roadmap')}
          </Link>
          <Link href="/login" className="btn btn-primary btn-sm">
            {t('Sign in')}
          </Link>
        </div>
      </header>
      <main className="px-4 py-8">{children}</main>
    </div>
  );
}

function WhatsNew() {
  const { t, lang } = useI18n();
  useTitle('What’s new');

  return (
    <div className="mx-auto flex max-w-2xl flex-col gap-4">
      <h1 className="text-[1.3rem] font-bold tracking-tight">{t('What’s new')}</h1>

      <ol className="relative flex flex-col gap-4 border-l border-border pl-5">
        {RELEASES.map((release, index) => (
          <li key={index} className="reveal relative" style={stagger(index)}>
            {/* A plain node on the rail. */}
            <span
              className="absolute -left-[27px] top-1 grid h-4 w-4 place-items-center rounded-full border border-border bg-surface"
              aria-hidden="true"
            >
              <span className="h-1.5 w-1.5 rounded-full bg-(--accent)" />
            </span>
            <section className="card lift p-4">
              <p className="field-hint mb-0.5 tabular">
                {new Date(`${release.date}T00:00:00`).toLocaleDateString(lang, { day: 'numeric', month: 'long' })}
              </p>
              <h2 className="mb-1.5 text-[1rem] font-bold">
                {release.icon} {t(release.title)}
              </h2>
              <ul className="flex flex-col gap-1 text-[0.88rem] text-muted">
                {release.points.map((point) => (
                  <li key={point} className="flex gap-1.5">
                    <span className="text-(--accent-read)">·</span>
                    {t(point)}
                  </li>
                ))}
              </ul>
            </section>
          </li>
        ))}
      </ol>
    </div>
  );
}
