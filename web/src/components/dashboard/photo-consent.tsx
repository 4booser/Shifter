'use client';

import { useState } from 'react';

import { consentsApi } from '@/lib/api/consents';
import { apiErrorMessage } from '@/lib/api/http';
import { useI18n } from '@/lib/i18n';

/**
 * The question a photo raises, asked where the photo is: reading one is the
 * one thing here that cannot work without an outside service, so it is asked
 * in the action that needs it rather than refused without a word. Agreed to
 * once, it holds for the account until taken back on the account page.
 */
export function PhotoConsent({ onAgreed, onCancel }: { onAgreed: () => void; onCancel: () => void }) {
  const { t } = useI18n();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const agree = async () => {
    setBusy(true);
    setError(null);

    try {
      await consentsApi.set({ photo_reading: true });
      onAgreed();
    } catch (caught) {
      setError(apiErrorMessage(caught));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div role="group" aria-label={t('Reading photos')} className="flex flex-col gap-2 rounded-(--radius) border border-(--accent)/40 bg-(--accent-soft) p-3">
      <p className="text-[0.88rem] font-semibold">{t('Reading the photo sends it to an outside service.')}</p>
      <p className="field-hint">
        {t('It gets the picture, without where, when and on what it was taken, and for a rota the name or initials that find your row. It sends back what it read. Shifter keeps no copy. A rota usually carries other people’s names.')}
      </p>
      <p className="field-hint">{t('Agreed once, it holds for your account until you take it back on the account page.')}</p>
      {/* The privacy policy's link goes here once its text is written. */}

      {error !== null && <p className="text-[0.85rem] text-danger-read">{error}</p>}

      <div className="flex flex-wrap gap-2">
        <button type="button" className="btn btn-primary btn-sm" disabled={busy} onClick={() => void agree()}>
          {t('Agree and read')}
        </button>
        <button type="button" className="btn btn-quiet btn-sm" disabled={busy} onClick={onCancel}>
          {t('Not now')}
        </button>
      </div>
    </div>
  );
}
