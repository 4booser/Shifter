'use client';

import { useEffect } from 'react';

import { isChunkError, reloadForNewBuild } from '@/lib/diagnostics/crash';
import { reportCaughtError } from '@/lib/diagnostics/report';

/**
 * The last resort, for a crash in the root layout itself. It replaces the
 * whole document, settings and dictionary included, so its few words are
 * written here in each language and the language is read straight from the
 * stored settings, the way the inline script in the layout reads the theme.
 */
const WORDS = {
  en: {
    title: 'Shifter could not start.',
    body: 'The error has been reported. Your records are safe.',
    reload: 'Reload',
  },
  ru: {
    title: 'Shifter не смог запуститься.',
    body: 'Об ошибке уже сообщено. Ваши записи на месте.',
    reload: 'Перезагрузить',
  },
  uk: {
    title: 'Shifter не зміг запуститися.',
    body: 'Про помилку вже повідомлено. Ваші записи на місці.',
    reload: 'Перезавантажити',
  },
} as const;

type Lang = keyof typeof WORDS;

function storedLanguage(): Lang {
  try {
    const language = (JSON.parse(localStorage.getItem('shifter.settings') ?? '{}') as { language?: string }).language;

    return language === 'ru' || language === 'uk' ? language : 'en';
  } catch {
    return 'en';
  }
}

export default function GlobalError({ error }: { error: Error & { digest?: string }; reset: () => void }) {
  const lang = typeof window === 'undefined' ? 'en' : storedLanguage();
  const words = WORDS[lang];

  useEffect(() => {
    reportCaughtError(error);

    if (isChunkError(error)) reloadForNewBuild();
  }, [error]);

  return (
    <html lang={lang}>
      <head>
        {/* The app's stylesheet went with the layout; these few rules stand in for it, dark grounds included. */}
        <style>{`
          :root { --bg: #f6f4ef; --ink: #1c1b18; --muted: #5f5b52; --accent: #4f46e5; --accent-ink: #fff; color-scheme: light dark; }
          @media (prefers-color-scheme: dark) { :root { --bg: #17181c; --ink: #ecebe6; --muted: #a8a59c; --accent: #8b85ff; --accent-ink: #17181c; } }
          body { margin: 0; min-height: 100dvh; display: grid; place-items: center; padding: 0 16px;
                 font-family: system-ui, sans-serif; background: var(--bg); color: var(--ink); }
          main { max-width: 420px; text-align: center; }
          h1 { font-size: 1.25rem; margin: 0; }
          p { margin: 8px 0 24px; color: var(--muted); }
          button { font: inherit; font-weight: 600; padding: 10px 18px; border-radius: 10px; border: 0;
                   background: var(--accent); color: var(--accent-ink); cursor: pointer; }
        `}</style>
      </head>
      <body>
        <main role="alert">
          <h1>{words.title}</h1>
          <p>{words.body}</p>
          <button type="button" onClick={() => window.location.reload()}>
            {words.reload}
          </button>
        </main>
      </body>
    </html>
  );
}
