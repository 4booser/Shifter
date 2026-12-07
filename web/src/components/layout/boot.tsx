'use client';

import { usePathname } from 'next/navigation';
import { useEffect, useLayoutEffect, useRef, useState } from 'react';

import { reportCollectedErrors } from '@/lib/diagnostics/report';
import { loadDictionary } from '@/lib/i18n';
import { bindSettingsToDocument, useSettings } from '@/lib/settings/store';

/** Client-side start-up: binds the settings store to the document (theme, accent, radius, motion) and retires… */
export function Boot({ children }: { children: React.ReactNode }) {
  // Everything the app draws depends on what only the browser knows — the
  // reader's language, their settings, their session — so it is drawn once
  // their dictionary is in. Until then the page shows what the build drew
  // (Prepaint, below), untouched.
  const [mounted, setMounted] = useState(false);

  // The landings are the exception. They carry their own words, in the
  // language of their address, so they are drawn into the HTML at build time
  // and shown before any dictionary arrives; and the document's language is
  // theirs, not the one the app's settings would write over it.
  // The addresses are LANDING_PATHS, written out: importing them would put a
  // module into the script every page of the app loads.
  const path = usePathname();
  const landing = path === '/' || path === '/uk';

  useEffect(() => (landing ? undefined : bindSettingsToDocument()), [landing]);

  /* Where the app took over the build's page, if it did; see below. */
  const drawnAt = useRef<string | null>(null);

  // Before paint, so the next page enters as pages do.
  useLayoutEffect(() => {
    if (drawnAt.current === null || drawnAt.current === path) return;

    delete document.documentElement.dataset['drawn'];
    drawnAt.current = null;
  }, [path]);

  /* The dictionary is fetched before the first word of the app is drawn. */
  useEffect(() => {
    if (landing || mounted) return;

    let alive = true;

    void loadDictionary(useSettings.getState().settings.language).finally(() => {
      if (!alive) return;

      // The page the build drew was on screen, and the app is about to draw
      // the same page over it: what is already there must not fade out and
      // rise in a second time. Lifted at the next step within the app.
      const root = document.documentElement;

      if (document.getElementById('prepaint')?.hasChildNodes() === true && root.dataset['prepaint'] !== 'covered') {
        root.dataset['drawn'] = '';
        drawnAt.current = path;
      }

      setMounted(true);
    });

    return () => {
      alive = false;
    };
    // `path` is the page the build drew, taken when the dictionary was asked
    // for: following it would restart the wait for a step taken while the
    // dictionary loads, and mark the later page as the one already drawn.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [landing, mounted]);

  /* A file dropped anywhere else is a file that is not opened. */
  useEffect(() => {
    const swallow = (event: DragEvent) => {
      if (event.dataTransfer?.types.includes('Files') !== true) return;

      event.preventDefault();
    };

    document.addEventListener('dragover', swallow);
    document.addEventListener('drop', swallow);

    return () => {
      document.removeEventListener('dragover', swallow);
      document.removeEventListener('drop', swallow);
    };
  }, []);

  // Whatever broke before React got here. Sent once, after the app is up, so a
  // failing report cannot be the thing that stops the page rendering.
  useEffect(() => {
    const timer = setTimeout(reportCollectedErrors, 2_000);

    return () => clearTimeout(timer);
  }, []);

  useEffect(() => {
    if (!('serviceWorker' in navigator)) return;

    // The escape hatch stays: set shifter.sw.kill and the next boot returns the app to plain HTTP.
    if (localStorage.getItem('shifter.sw.kill') !== null) {
      void navigator.serviceWorker.getRegistrations().then((registrations) => {
        for (const registration of registrations) void registration.unregister();
      });

      if ('caches' in window) {
        void caches.keys().then((keys) => {
          for (const key of keys) void caches.delete(key);
        });
      }

      return;
    }

    // Everyone gets the worker now: it is versioned per deploy and sweeps caches that are not its own vintage, so…
    void navigator.serviceWorker.register('/sw.js').catch(() => {
      // A refused registration leaves the site exactly as it was: online-only.
    });

    /* A deploy landing under an open tab. */
    // Only where one was already in charge: the first registration of a person's first visit also fires this, and…
    const hadController = navigator.serviceWorker.controller !== null;
    let swapped = false;

    const onSwap = () => {
      if (swapped || !hadController) return;

      swapped = true;
      window.location.reload();
    };

    navigator.serviceWorker.addEventListener('controllerchange', onSwap);

    return () => navigator.serviceWorker.removeEventListener('controllerchange', onSwap);
  }, []);

  if (!mounted && !landing) return <Prepaint>{children}</Prepaint>;

  return <>{children}</>;
}

/**
 * The page as the build drew it, shown until the app is ready to draw it.
 *
 * Everything the app draws depends on what only the browser knows — the
 * reader's language, their settings, their session — so it is drawn once
 * the dictionary is in, and never hydrated over the build's guess. The HTML
 * the build wrote is not thrown away for that wait: on the build machine
 * the page is drawn into this box, and in the browser the box claims to hold
 * raw HTML, which hydration leaves exactly as it found it. React never reads
 * the words inside, so a reader whose language or settings differ from the
 * build's causes no mismatch; when the app is ready the box is replaced
 * whole. Inert, because nothing in it is wired up: a field typed into here
 * would lose its letters at the swap.
 *
 * On a later visit to another page within the app the box is simply empty,
 * as the wait was before.
 */
function Prepaint({ children }: { children: React.ReactNode }) {
  if (typeof window === 'undefined') {
    return (
      <div id="prepaint" inert>
        {children}
      </div>
    );
  }

  return <div id="prepaint" inert suppressHydrationWarning dangerouslySetInnerHTML={{ __html: '' }} />;
}
