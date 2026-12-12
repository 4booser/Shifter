'use client';

import Link from 'next/link';

import { useI18n } from '@/lib/i18n';
import { useTitle } from '@/lib/use-title';

/** A wrong address, in the app's own skin. */
export default function NotFound() {
  const { t } = useI18n();
  useTitle('There is no such page');

  return (
    <div className="grid min-h-dvh place-items-center bg-(--bg) px-4 text-ink">
      <main className="w-full max-w-md text-center">
        {/* A whole page load: the landing's own script, which sends a reader
            on to their language or to their calendar, runs only then. */}
        <a href="/" className="mb-8 inline-flex items-center gap-2 text-lg font-extrabold tracking-tight">
          <span className="grid h-8 w-8 place-items-center rounded-[10px] bg-(--accent) text-(--accent-ink)">S</span>
          Shifter
        </a>

        <p className="text-display leading-none font-black tabular text-muted-foreground">404</p>

        <h1 className="mt-3 text-xl font-bold">{t('There is no such page')}</h1>
        <p className="field-hint mt-1.5">
          {t('The address may have a typo in it, or the thing it pointed at is gone.')}
        </p>

        <Link
          href="/dashboard"
          className="mt-6 inline-flex items-center gap-2 rounded-(--radius) bg-(--accent) px-4 py-2.5 text-sm font-semibold text-(--accent-ink)"
        >
          {t('Go to the calendar')}
        </Link>
      </main>
    </div>
  );
}
