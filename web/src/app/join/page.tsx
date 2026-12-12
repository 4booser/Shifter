'use client';

import { useRouter, useSearchParams } from 'next/navigation';
import { Suspense, useLayoutEffect, useState } from 'react';

import { readSession } from '@/lib/api/http';
import { apiErrorMessage } from '@/lib/api/http';
import { teamApi } from '@/lib/api/team';
import { useI18n } from '@/lib/i18n';
import { useTitle } from '@/lib/use-title';

export default function JoinPage() {
  // The address is the browser's to read, so the build cannot: what it
  // draws into the HTML is the fallback, the invitation with its code still
  // to come. That is the door nearly everybody who opens this page cold is
  // shown, since they came by an invite link.
  return (
    <Suspense fallback={<Join code={null} />}>
      <JoinByLink />
    </Suspense>
  );
}

/** The invite link a code becomes: shifter.ink/join?code=ABCDEF. */
function JoinByLink() {
  const params = useSearchParams();

  return <Join code={(params.get('code') ?? '').toUpperCase().slice(0, 12)} />;
}

/** The page for a code, or, drawn by the build, for a code nobody has read yet (null). */
function Join({ code }: { code: string | null }) {
  const router = useRouter();
  const { t } = useI18n();
  // Named as its button is: in Russian the two are one phrase, and the build
  // can only put the page into another language if each phrase on it is one
  // key (scripts/first-paint.mjs).
  useTitle('Join the crew');

  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [ready, setReady] = useState(false);

  // Before paint: the page the build drew is on screen until the app takes
  // over, and an empty frame between the two would blink.
  useLayoutEffect(() => {
    if (code === null) return;

    if (readSession() === null) {
      router.replace(`/login?returnUrl=${encodeURIComponent(`/join?code=${code}`)}`);

      return;
    }

    setReady(true);
  }, [router, code]);

  // Nothing to show yet in the browser, where the session decides between
  // this page and the sign-in; on the build machine, the invitation.
  if (!ready && code !== null) return null;

  const join = () => {
    if (code === null) return;

    setBusy(true);
    setError(null);

    teamApi
      .join(code, name.trim() === '' ? null : name.trim())
      .then(() => router.replace('/schedule'))
      .catch((caught) => {
        setError(apiErrorMessage(caught));
        setBusy(false);
      });
  };

  // A link that lost its code — copied out of a message that wrapped, or typed from a photograph — landed on a…
  if (code !== null && code.length < 4) {
    return (
      <div className="auth-scene grid min-h-dvh place-items-center px-4 py-10">
        <div className="card rise glow w-full max-w-sm p-7 text-center">
          <span className="text-[2.4rem]">🤝</span>
          <h1 className="mt-2 text-2xl font-bold tracking-tight">{t('This invite has no code')}</h1>
          <p className="field-hint mb-4 mt-1">
            {t('The link is cut short. Ask for it again, or type the code on the rota page.')}
          </p>

          <button type="button" className="btn btn-primary w-full" onClick={() => router.replace('/schedule')}>
            {t('To the rota')}
          </button>

          <button type="button" className="btn btn-quiet mt-2 w-full" onClick={() => router.replace('/dashboard')}>
            {t('Not now')}
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="auth-scene grid min-h-dvh place-items-center px-4 py-10">
      <div className="card rise glow w-full max-w-sm p-7 text-center">
        <span className="text-[2.4rem]">🤝</span>
        <h1 className="mt-2 text-2xl font-bold tracking-tight">{t('You are invited to a crew')}</h1>
        <p className="field-hint mb-4 mt-1">
          {t('Code')}: <strong className="tabular tracking-widest">{code ?? '······'}</strong>
        </p>

        <label className="mb-3 block text-left">
          <span className="field-label">{t('Name the crew sees (optional)')}</span>
          <input
            className="field-input"
            value={name}
            onChange={(event) => setName(event.target.value)}
            maxLength={40}
          />
        </label>

        {error !== null && <p className="mb-2 text-sm text-danger-read">{error}</p>}

        <button type="button" className="btn btn-primary w-full" disabled={busy} onClick={join}>
          {busy ? '…' : t('Join the crew')}
        </button>

        <button type="button" className="btn btn-quiet mt-2 w-full" onClick={() => router.replace('/dashboard')}>
          {t('Not now')}
        </button>
      </div>
    </div>
  );
}
