'use client';

import { useEffect, useRef, useState } from 'react';

import {
  TaxProfile,
  TaxReading,
  emptyTaxDraft,
  taxApi,
  taxCurrencyNotice,
  taxDraftFrom,
  taxShowsCeiling,
} from '@/lib/api/tax';
import { useI18n } from '@/lib/i18n';
import { useSettings } from '@/lib/settings/store';
import { Money } from '@/components/ui/bits';

/**
 * The year against the ceiling somebody entered themselves.
 *
 * The year is the report's: a sole trader filing in January opens last year's
 * report, and the card has to be about that year rather than the one that
 * started a fortnight ago with nothing in it.
 */
export function TaxCard({ year }: { year: number }) {
  const { t, lang } = useI18n();

  // Counted in the currency the app shows money in, so the ceiling is read
  // in the same money as everything around it.
  const base = useSettings((state) => state.settings.baseCurrency);

  const [reading, setReading] = useState<TaxReading | null>(null);
  // The year before, where this one has nothing: its figures are where a new
  // year's arrangement usually starts.
  const [before, setBefore] = useState<TaxProfile | null>(null);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState<TaxProfile>(() => emptyTaxDraft(year));

  // The year and currency on screen now. A save's reload answers after the
  // report may have moved to another year; it is dropped rather than shown
  // under that year's heading.
  const onScreen = useRef('');

  onScreen.current = `${year}:${base}`;

  const load = () => {
    let shut = false;
    const asked = `${year}:${base}`;
    const live = () => !shut && onScreen.current === asked;

    void taxApi
      .read(year, base)
      .then((response) => {
        if (!live()) return;

        setReading(response);
        // A year without its own arrangement starts blank, never on the
        // figures of whichever year was on screen a moment ago.
        setDraft(response.profile ?? emptyTaxDraft(year));

        if (response.profile !== null) {
          setBefore(null);

          return;
        }

        void taxApi
          .read(year - 1, base)
          .then((previous) => {
            if (live()) setBefore(previous.profile);
          })
          .catch(() => undefined);
      })
      .catch(() => {
        if (live()) setReading({ profile: null });
      });

    return () => {
      shut = true;
    };
  };

  useEffect(() => {
    // Another year on screen: nothing of the last one stays up while it loads.
    setReading(null);
    setBefore(null);
    setEditing(false);

    return load();
    // `load` is built anew on every render; the read follows the year and the
    // base it asks with, and nothing else.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [year, base]);

  if (reading === null) return null;

  const has = reading.profile !== null;
  const currency = reading.currency ?? null;
  const notice = taxCurrencyNotice(reading);

  const number = (value: number | null) => (value === null ? '' : String(value));
  const parse = (value: string) => (value.trim() === '' ? null : Number(value));

  const field = (
    label: string,
    key: 'percent' | 'fixed_monthly' | 'social_monthly' | 'annual_limit',
    hint?: string,
  ) => (
    <label className="flex flex-col gap-1">
      <span className="field-label">{t(label)}</span>
      <input
        type="number"
        inputMode="decimal"
        step="0.01"
        min="0"
        className="field-input"
        placeholder={t('not stated')}
        value={number(draft[key])}
        onChange={(event) => setDraft({ ...draft, [key]: parse(event.target.value) })}
      />
      {hint !== undefined && <span className="field-hint">{t(hint)}</span>}
    </label>
  );

  return (
    <section className="card reveal p-4">
      <div className="panel-head mb-2">
        <span>{has ? reading.profile!.name : t('Your tax arrangement')}</span>
        <button type="button" className="btn btn-quiet btn-sm" onClick={() => setEditing(!editing)}>
          {editing ? t('Close') : has ? t('Edit') : t('Set it up')}
        </button>
      </div>

      {!has && !editing && (
        <p className="field-hint">
          {t('Enter the rates from your own registration and this will keep a running total against your own ceiling. It ships no rates of its own — they change by law and by year, and a wrong one here is a confident lie about what you owe.')}
        </p>
      )}

      {!has && !editing && before !== null && (
        <button
          type="button"
          className="btn btn-quiet btn-sm mt-2"
          onClick={() => {
            setDraft(taxDraftFrom(before, year));
            setEditing(true);
          }}
        >
          {t('Take from {year}').replace('{year}', String(before.year))}
        </button>
      )}

      {has && !editing && (
        <>
          <dl className="flex flex-col gap-1 text-[0.88rem]">
            <div className="flex justify-between gap-2">
              <dt className="text-muted">
                {reading.profile!.basis === 'paid' && reading.fell_back_to_earned !== true
                  ? t('Received this year')
                  : t('Earned this year')}
              </dt>
              <dd className="tabular"><Money value={reading.income ?? 0} currency={currency} /></dd>
            </div>
            {reading.on_income !== null && reading.on_income !== undefined && (
              <div className="flex justify-between gap-2">
                <dt className="text-muted">
                  {t('At')} {reading.profile!.percent}%
                </dt>
                <dd className="tabular"><Money value={reading.on_income} currency={currency} /></dd>
              </div>
            )}
            {reading.flat !== null && reading.flat !== undefined && (
              <div className="flex justify-between gap-2">
                <dt className="text-muted">{t('Flat, months so far')}</dt>
                <dd className="tabular"><Money value={reading.flat} currency={currency} /></dd>
              </div>
            )}
            {reading.social !== null && reading.social !== undefined && (
              <div className="flex justify-between gap-2">
                <dt className="text-muted">{t('Contributions, months so far')}</dt>
                <dd className="tabular"><Money value={reading.social} currency={currency} /></dd>
              </div>
            )}
            <div className="mt-1 flex justify-between gap-2 border-t border-(--border) pt-1 font-semibold">
              <dt>{t('By your own figures')}</dt>
              <dd className="tabular"><Money value={reading.total ?? 0} currency={currency} /></dd>
            </div>
          </dl>

          {notice.kind === 'converted' && (
            <p className="field-hint mt-2">
              {t('Counted in {currency}: money in {codes} is converted at the National Bank rate of the day it arrived, and what the shifts came to at the rate of the last day of each month.')
                .replace('{currency}', notice.currency)
                .replace('{codes}', notice.from.join(', '))}
            </p>
          )}

          {notice.kind === 'unconverted' && (
            <p className="field-hint mt-2 !text-warn-read">
              {t('There is no rate for {codes}, so that money is left out of the figures above and the share of your ceiling is not shown.')
                .replace('{codes}', notice.codes.join(', '))}
            </p>
          )}

          {/* The half nobody can do in their head. */}
          {taxShowsCeiling(reading) && reading.limit_used != null && (
            <div className="mt-3">
              <div className="mb-1 flex justify-between gap-2 text-[0.84rem]">
                <span className="text-muted">{t('Of your stated ceiling')}</span>
                <span
                  className={`tabular font-semibold ${
                    reading.limit_used >= 0.9 ? 'text-danger-read' : reading.limit_used >= 0.7 ? 'text-warn-read' : ''
                  }`}
                >
                  {Math.round(reading.limit_used * 100)}%
                </span>
              </div>
              <div className="h-2 w-full overflow-hidden rounded-full bg-(--surface-2)">
                <div
                  className="h-full rounded-full"
                  style={{
                    width: `${Math.min(100, reading.limit_used * 100)}%`,
                    background:
                      reading.limit_used >= 0.9
                        ? 'var(--danger)'
                        : reading.limit_used >= 0.7
                          ? 'var(--warn)'
                          : 'var(--accent)',
                  }}
                />
              </div>

              {reading.limit_on !== null && reading.limit_on !== undefined && (
                <p className="field-hint mt-1.5">
                  {t('At this pace you reach it around')}{' '}
                  {new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'long' }).format(
                    new Date(`${reading.limit_on}T12:00:00`),
                  )}
                  {'. '}
                  {t('A straight line through the year so far, nothing cleverer.')}
                </p>
              )}
            </div>
          )}

          {reading.fell_back_to_earned === true && (
            <p className="field-hint mt-2 !text-warn-read">
              {t('You asked to count money received, and no payments are recorded for this year — this is what the shifts came to instead.')}
            </p>
          )}
        </>
      )}

      {editing && (
        <div className="flex flex-col gap-3">
          <label className="flex flex-col gap-1">
            <span className="field-label">{t('What it is called')}</span>
            <input
              className="field-input"
              maxLength={60}
              placeholder={t('ФОП 2 група')}
              value={draft.name}
              onChange={(event) => setDraft({ ...draft, name: event.target.value })}
            />
          </label>

          {field('Per cent of income', 'percent', 'Leave blank if the arrangement has no percentage. Blank is not zero.')}
          {field('Flat, per month', 'fixed_monthly')}
          {field('Contributions, per month', 'social_monthly')}
          {field('Ceiling for the year', 'annual_limit', 'From your own registration. Nothing here is filled in for you.')}

          <label className="flex flex-col gap-1">
            <span className="field-label">{t('Count')}</span>
            <select
              className="field-input"
              value={draft.basis}
              onChange={(event) => setDraft({ ...draft, basis: event.target.value })}
            >
              <option value="paid">{t('money that arrived')}</option>
              <option value="earned">{t('what the shifts came to')}</option>
            </select>
            <span className="field-hint">
              {t('These are different numbers in a trade that is paid late, and a ceiling is on what arrived.')}
            </span>
          </label>

          <div className="flex gap-2">
            <button
              type="button"
              className="btn btn-primary flex-1"
              disabled={draft.name.trim() === ''}
              onClick={() => {
                // Always under the year on screen, whichever year the figures came from.
                void taxApi.save({ ...draft, year }).then(() => {
                  setEditing(false);
                  load();
                });
              }}
            >
              {t('Save')}
            </button>
            {has && (
              <button
                type="button"
                className="btn btn-quiet"
                onClick={() => {
                  void taxApi.remove(year).then(() => {
                    setEditing(false);
                    load();
                  });
                }}
              >
                {t('Remove')}
              </button>
            )}
          </div>
        </div>
      )}
    </section>
  );
}
