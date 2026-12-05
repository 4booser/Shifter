'use client';

import { useCallback, useEffect, useState } from 'react';

import { HttpError, apiErrorMessage } from '@/lib/api/http';
import { BlockedPerson, REPORT_REASONS, ReportReason, ReportTarget, moderationApi } from '@/lib/api/gigs';
import { useI18n } from '@/lib/i18n';
import { pushToast } from '@/lib/toast';
import { Alert } from '@/components/ui/bits';
import { Icon } from '@/components/ui/icon';
import { Modal } from '@/components/ui/modal';

/** A repeated complaint answers 409, but the hiding asked for with it still happened on the server. */
export function hiddenAnyway(caught: unknown, block: boolean): boolean {
  return block && caught instanceof HttpError && caught.code === 'gig.reported';
}

/** A complaint about a listing or a card, and, if the person wants, never seeing whoever posted it again. */
export function ReportModal({
  target,
  title,
  onClose,
  onDone,
}: {
  target: ReportTarget;
  /** What the person is complaining about, in the words they saw it under. */
  title: string;
  onClose: () => void;
  /** Called once it went through, with whether the poster is now out of sight. */
  onDone: (blocked: boolean) => void;
}) {
  const { t } = useI18n();
  const [reason, setReason] = useState<ReportReason | null>(null);
  const [text, setText] = useState('');
  const [block, setBlock] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const send = async () => {
    setBusy(true);
    setError(null);

    try {
      // Hiding somebody needs no complaint: a person who would rather not
      // see a venue again owes nobody a reason.
      if (reason !== null) {
        await moderationApi.report(target, { reason, text: text.trim() === '' ? null : text.trim(), block });
      } else {
        await moderationApi.block(target);
      }

      pushToast({
        icon: block ? '🙈' : '🚩',
        title: reason !== null ? t('Complaint sent') : t('Hidden'),
        text: block ? t('You will not see each other on the board any more.') : t('The team will look at it.'),
      });
      onDone(block);
    } catch (caught) {
      // Complained already: the complaint stands, and the hiding asked for
      // this time went through on the server all the same.
      if (hiddenAnyway(caught, block)) {
        pushToast({ icon: '🙈', title: t('Hidden'), text: t('You will not see each other on the board any more.') });
        onDone(true);
        return;
      }

      setError(apiErrorMessage(caught));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal open title={`${t('Complain')} — ${title}`} onClose={onClose}>
      <div className="flex flex-col gap-3">
        {error !== null && <Alert onDismiss={() => setError(null)}>{error}</Alert>}
        <fieldset className="flex flex-col gap-1.5">
          <legend className="field-label">{t('What is wrong with it?')}</legend>
          {REPORT_REASONS.map((option) => (
            <label key={option.id} className="flex items-center gap-2 text-[0.9rem]">
              <input
                type="radio"
                name="report-reason"
                checked={reason === option.id}
                onChange={() => setReason(option.id)}
              />
              {t(option.label)}
            </label>
          ))}
        </fieldset>
        {reason !== null && (
          <label>
            <span className="field-label">{t('In a few words, if you like')}</span>
            <textarea
              className="field-input min-h-16 w-full"
              maxLength={300}
              value={text}
              onChange={(event) => setText(event.target.value)}
            />
          </label>
        )}
        <label className="flex items-start gap-2 text-[0.9rem]">
          <input type="checkbox" className="mt-1" checked={block} onChange={(event) => setBlock(event.target.checked)} />
          <span>{t('Hide this person: neither of you sees the other on the board, and neither can answer the other.')}</span>
        </label>
        <p className="field-hint">{t('The team reads every complaint. Nobody is told who sent it.')}</p>
        <button
          type="button"
          className="btn btn-primary w-full"
          disabled={busy || (reason === null && !block)}
          onClick={() => void send()}
        >
          {reason === null && block ? t('Just hide them') : t('Send the complaint')}
        </button>
      </div>
    </Modal>
  );
}

/** The quiet way into a complaint, on a card that is not the reader's own. */
export function ReportButton({
  target,
  title,
  onHidden,
}: {
  target: ReportTarget;
  title: string;
  /** The poster is now out of sight, so whatever shows them should look again. */
  onHidden?: () => void;
}) {
  const { t } = useI18n();
  const [open, setOpen] = useState(false);

  return (
    <>
      <button
        type="button"
        className="text-faint transition-colors hover:text-danger-read"
        title={t('Report or hide')}
        aria-label={t('Report or hide')}
        onClick={() => setOpen(true)}
      >
        <Icon name="warn" size={14} />
      </button>
      {open && (
        <ReportModal
          target={target}
          title={title}
          onClose={() => setOpen(false)}
          onDone={(blocked) => {
            setOpen(false);
            if (blocked) onHidden?.();
          }}
        />
      )}
    </>
  );
}

/** The people the reader chose not to see, and the way to see them again. Nothing at all while there are none. */
export function BlockedPeople({
  version = 0,
  onChanged,
}: {
  /** Goes up each time somebody is hidden elsewhere on the page, so the list reads itself again. */
  version?: number;
  onChanged: () => void;
}) {
  const { t } = useI18n();
  const [people, setPeople] = useState<BlockedPerson[]>([]);

  const load = useCallback(() => {
    void moderationApi.blocks().then(setPeople).catch(() => setPeople([]));
  }, []);

  useEffect(load, [load, version]);

  if (people.length === 0) return null;

  return (
    <details className="card p-3 text-[0.88rem]">
      <summary className="cursor-pointer text-muted">
        {t('People you hid')} · {people.length}
      </summary>
      <ul className="mt-2 flex flex-col gap-1.5">
        {people.map((person) => (
          <li key={person.id} className="flex items-center gap-2">
            <span className="min-w-0 flex-1 truncate">{person.label || t('Somebody')}</span>
            <button
              type="button"
              className="btn btn-quiet btn-sm"
              onClick={() =>
                void moderationApi
                  .unblock(person.id)
                  .then(() => {
                    load();
                    onChanged();
                  })
                  .catch((caught) => pushToast({ icon: '⚠️', title: apiErrorMessage(caught) }))
              }
            >
              {t('Show again')}
            </button>
          </li>
        ))}
      </ul>
    </details>
  );
}
