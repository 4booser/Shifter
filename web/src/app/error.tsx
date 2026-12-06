'use client';

import { useEffect } from 'react';

import { useI18n } from '@/lib/i18n';
import { isChunkError, reloadForNewBuild } from '@/lib/diagnostics/crash';
import { reportCaughtError } from '@/lib/diagnostics/report';

/**
 * A crash outside any page's own boundary: in the frame itself, or on a page
 * drawn without it. The root layout and the dictionary are still there, so it
 * speaks the person's language and offers the way back to the calendar.
 */
export default function RouteError({ error }: { error: Error & { digest?: string }; reset: () => void }) {
  const { t } = useI18n();

  useEffect(() => {
    reportCaughtError(error);

    if (isChunkError(error)) reloadForNewBuild();
  }, [error]);

  return (
    <div className="grid min-h-dvh place-items-center bg-(--bg) px-4 text-ink">
      <main role="alert" className="w-full max-w-md text-center" data-testid="route-crashed">
        <h1 className="text-xl font-bold">{t('This page could not be shown.')}</h1>
        <p className="field-hint mt-1.5">{t('The error has been reported. Your records are safe.')}</p>
        <div className="mt-6 flex flex-wrap justify-center gap-2">
          {/* No icons and a plain link rather than next/link: this file rides
              with every page, and both would be a second copy in its chunk.
              After a crash a full load of the calendar is the cleaner start. */}
          <button type="button" className="btn btn-primary" onClick={() => window.location.reload()}>
            {t('Reload')}
          </button>
          <a href="/dashboard" className="btn">
            {t('Go to the calendar')}
          </a>
        </div>
      </main>
    </div>
  );
}
