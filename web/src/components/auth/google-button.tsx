'use client';

import { useEffect, useRef, useState } from 'react';

import { authApi } from '@/lib/api/auth';
import { useI18n } from '@/lib/i18n';

/** The slice of Google Identity Services this app uses. */
interface GoogleAccounts {
  accounts: {
    id: {
      initialize(options: {
        client_id: string;
        callback: (response: { credential: string }) => void;
      }): void;
      renderButton(parent: HTMLElement, options: Record<string, unknown>): void;
    };
  };
}

declare global {
  interface Window {
    google?: GoogleAccounts;
  }
}

let loading: Promise<void> | null = null;

function loadScript(hl: string): Promise<void> {
  loading ??= new Promise<void>((resolve, reject) => {
    if (window.google !== undefined) return resolve();

    const script = document.createElement('script');

    // hl pinned to the app's language: Google otherwise guesses from its
    // own cookies, and an English page grew a Ukrainian button.
    script.src = `https://accounts.google.com/gsi/client?hl=${hl}`;
    script.async = true;
    script.defer = true;
    script.onload = () => resolve();
    script.onerror = () => reject(new Error('Google sign-in failed to load.'));
    document.head.appendChild(script);
  });

  return loading;
}

/** The widths Google draws a button at: it refuses anything outside them. */
export const googleWidth = (room: number): number => Math.min(400, Math.max(200, Math.floor(room)));

/**
 * Google draws its own button into the host.
 *
 * It is drawn once the host is laid out and as wide as the card. It used to be
 * drawn while the host was still display:none, measured 0, fell back to
 * 320px, and on a phone pushed the sign-in card past the edge of the screen.
 * It is drawn again whenever the card changes width, so it always matches the
 * button under it.
 */
export function GoogleButton({ onCredential }: { onCredential: (credential: string) => void }) {
  const { lang } = useI18n();
  const host = useRef<HTMLDivElement>(null);
  const [clientId, setClientId] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;

    void authApi
      .googleConfig()
      .then(async (config) => {
        const id = config.client_id?.trim();

        if (!id || cancelled) return;

        await loadScript(lang === 'ru' ? 'ru' : lang === 'uk' ? 'uk' : 'en');

        if (cancelled || window.google === undefined) return;

        setClientId(id);
      })
      .catch(() => undefined);

    return () => {
      cancelled = true;
    };
  }, [lang]);

  useEffect(() => {
    const node = host.current;
    const google = window.google;

    if (clientId === null || node === null || google === undefined) return;

    google.accounts.id.initialize({
      client_id: clientId,
      callback: (response) => onCredential(response.credential),
    });

    const dark = ['dark', 'night', 'ocean', 'plum', 'gradient'].includes(
      document.documentElement.dataset['theme'] ?? '',
    );

    let drawn = 0;

    const draw = () => {
      const width = googleWidth(node.clientWidth);

      if (width === drawn) return;

      drawn = width;
      node.replaceChildren();
      google.accounts.id.renderButton(node, {
        type: 'standard',
        theme: dark ? 'filled_black' : 'outline',
        size: 'large',
        shape: 'pill',
        text: 'continue_with',
        width,
        // Google guesses the locale from its own cookies otherwise, and an
        // English page grew a Ukrainian button — the card names its own.
        locale: lang === 'ru' ? 'ru' : lang === 'uk' ? 'uk' : 'en',
      });
    };

    draw();

    const watch = new ResizeObserver(draw);

    watch.observe(node);

    return () => watch.disconnect();
    // onCredential is stable enough per page; re-rendering the Google iframe on every parent render would flicker…
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [clientId, lang]);

  // Laid out the moment there is a button to draw, so its width is the card's;
  // never wider than the card, whatever Google does with the number.
  return <div ref={host} className={clientId === null ? 'hidden' : 'flex w-full max-w-full justify-center overflow-hidden'} />;
}
