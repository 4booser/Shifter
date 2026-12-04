'use client';

import { useEffect, useState } from 'react';

import { Consents, consentsApi } from '@/lib/api/consents';
import { apiErrorMessage } from '@/lib/api/http';
import { useI18n } from '@/lib/i18n';
import { Alert } from '@/components/ui/bits';

type Key = 'model_wording' | 'photo_reading';

/**
 * What may leave for an outside service, one switch each, both off until
 * switched on. A switch is offered only where this server has the service,
 * or where it is on and has to be switchable off.
 */
export function OutsideSection() {
  const { t } = useI18n();
  const [consents, setConsents] = useState<Consents | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    void consentsApi
      .get()
      .then(setConsents)
      .catch((caught) => setError(apiErrorMessage(caught)));
  }, []);

  const flip = (key: Key, on: boolean) => {
    if (consents === null) return;

    const before = consents;

    setConsents({ ...consents, [key]: on });
    setError(null);

    void consentsApi
      .set({ [key]: on })
      .then(setConsents)
      .catch((caught) => {
        setConsents(before);
        setError(apiErrorMessage(caught));
      });
  };

  const model = consents !== null && (consents.model_available || consents.model_wording);
  const photo = consents !== null && (consents.photo_available || consents.photo_reading);

  return (
    <section id="outside" className="card reveal scroll-mt-20 p-4">
      <h2 className="mb-1 text-[0.98rem] font-bold">{t('Outside services')}</h2>
      {(model || photo) && (
        <p className="field-hint mb-3">
          {t('Everything is counted on Shifter’s own server. These are the only things that can go further, and only once you switch them on.')}
        </p>
      )}

      {consents !== null && !model && !photo && (
        <p className="field-hint">{t('This server sends nothing to outside services.')}</p>
      )}

      {model && (
        <label className="mb-3 flex items-start gap-2">
          <input
            type="checkbox"
            className="mt-1"
            checked={consents.model_wording}
            onChange={(event) => flip('model_wording', event.target.checked)}
          />
          <span>
            <span className="block text-[0.9rem] font-semibold">
              {t('Word the summary and the assistant’s answers with a model')}
            </span>
            <span className="field-hint block">
              {t('The words come from Google Gemini. For the summary it is sent the month’s figures: earnings, shifts and hours, the goal and progress, the forecast, the best day, the share of tips, the next payout and when today’s shift is. For the assistant, your question exactly as typed and the period’s earned, net, tax, deductions, tip-out, the hours and earnings by place (places under stand-ins), the period before and the payout due. Never your name, login, e-mail or phone. Off, Shifter writes the same figures in its own words.')}
            </span>
          </span>
        </label>
      )}

      {photo && (
        <label className="flex items-start gap-2">
          <input
            type="checkbox"
            className="mt-1"
            checked={consents.photo_reading}
            onChange={(event) => flip('photo_reading', event.target.checked)}
          />
          <span>
            <span className="block text-[0.9rem] font-semibold">{t('Read photos of rotas and receipts')}</span>
            <span className="field-hint block">
              {t('A photo is read by an outside service. It gets the picture, without where, when and on what it was taken, and for a rota the name or initials that find your row. Without this, importing from a photo asks first.')}
            </span>
          </span>
        </label>
      )}

      {error !== null && <Alert kind="error">{error}</Alert>}

      {/* The privacy policy's link goes here once its text is written. */}
    </section>
  );
}
