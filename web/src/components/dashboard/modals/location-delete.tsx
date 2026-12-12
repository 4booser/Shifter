'use client';

import { useEffect, useRef } from 'react';
import { create } from 'zustand';

import { Modal } from '@/components/ui/modal';
import { apiErrorMessage } from '@/lib/api/http';
import { WorkLocation } from '@/lib/calendar/models';
import { useI18n } from '@/lib/i18n';
import { catalogueActions, useCalendar } from '@/lib/store/calendar';

type Words = { t: (key: string) => string; n: (count: number, key: string) => string };

/** Which question is on the screen: the first, or the second one the server's refusal asks. */
type Asking = { location: WorkLocation; inUse: boolean };

type Question = { asking: Asking | null; busy: boolean; error: string | null };

/** Where the question stands, apart from any page: the store the dialog draws. */
export const locationDeleteQuestion = create<Question>(() => ({
  asking: null,
  busy: false,
  error: null,
}));

/**
 * The second question, when the server says shifts still use the place.
 *
 * Built here from the refusal's code and the shifts the page already holds:
 * the server's own sentence was English with the number inside it, which no
 * dictionary can translate, and it reached the person as it was.
 */
export function inUseQuestion({ t, n }: Words, location: WorkLocation, templates: { location_id: number | null }[]): string {
  const count = templates.filter((item) => item.location_id === location.id).length;
  const said =
    count > 0
      ? t('{shifts} still use this place.').replace('{shifts}', n(count, 'shifts'))
      : t('Shifts still use this place.');

  return `${said} ${t('Delete it anyway to remove it from them, or archive it to keep the history.')}\n\n${t('Detach those shifts from the place and delete it anyway?')}`;
}

/**
 * Deleting a place is a two-step conversation: the server refuses while shift
 * templates point at it, and only then is the person asked about detaching
 * them. Both steps are asked in the page's own dialog, in its language, rather
 * than in the browser's, which wrote its buttons in the browser's language and
 * could not offer the archive the question itself suggests.
 */
export function confirmDeleteLocation(location: WorkLocation): void {
  locationDeleteQuestion.setState({ asking: { location, inUse: false }, busy: false, error: null });
}

/**
 * Escape and the backdrop close the browser's dialog whatever is in flight,
 * so the question goes with it rather than lingering unseen; an answer still
 * on its way then asks nothing more.
 */
export function leaveLocationDelete(): void {
  locationDeleteQuestion.setState({ asking: null, error: null });
}

/** Whether the question on the screen is still about this place. */
const stillAbout = (location: WorkLocation) => locationDeleteQuestion.getState().asking?.location.id === location.id;

/** The answer that deletes: the place alone at first, and with its shifts detached once the server has said they hold it. */
export async function deleteAsAsked(): Promise<void> {
  const { asking } = locationDeleteQuestion.getState();

  if (asking === null) return;

  const { location, inUse } = asking;
  let refused = false;

  locationDeleteQuestion.setState({ busy: true, error: null });

  try {
    await catalogueActions.deleteLocation(location.id, inUse, () => {
      refused = true;
    });

    if (stillAbout(location)) locationDeleteQuestion.setState({ asking: refused ? { location, inUse: true } : null });
  } finally {
    locationDeleteQuestion.setState({ busy: false });
  }
}

/** The answer the second question suggests: the place kept with its history, and out of the way. */
export async function archiveInstead(): Promise<void> {
  const { asking } = locationDeleteQuestion.getState();

  if (asking === null) return;

  locationDeleteQuestion.setState({ busy: true, error: null });

  try {
    await catalogueActions.archiveLocation(asking.location.id, true);

    if (stillAbout(asking.location)) leaveLocationDelete();
  } catch (caught) {
    if (stillAbout(asking.location)) locationDeleteQuestion.setState({ error: apiErrorMessage(caught) });
  } finally {
    locationDeleteQuestion.setState({ busy: false });
  }
}

/** The question itself, drawn by the calendar page over the list or the dialog that asked it. */
export function LocationDeleteQuestion() {
  return <LocationDeleteDialog {...locationDeleteQuestion()} />;
}

/** The dialog for where the question stands. */
export function LocationDeleteDialog({ asking, busy, error }: Question) {
  const templates = useCalendar((state) => state.templates);
  const words = useI18n();
  const { t } = words;
  const keep = useRef<HTMLButtonElement>(null);

  // A question about deleting starts on the answer that deletes nothing, so
  // an Enter pressed out of habit keeps the place. The dialog has been opened
  // by the time this runs: a child's effects run before its parent's. Asked
  // again once an answer is back, as the buttons were disabled while it was
  // on its way and a disabled button cannot hold focus.
  useEffect(() => {
    if (asking !== null && !busy) keep.current?.focus();
  }, [asking, busy]);

  if (asking === null) return null;

  const { location, inUse } = asking;

  return (
    <Modal open title={`${t('Delete')}: ${location.name}`} onClose={leaveLocationDelete}>
      <p className="whitespace-pre-line text-md [overflow-wrap:anywhere]">
        {inUse ? inUseQuestion(words, location, templates) : t('Delete this? It cannot be undone.')}
      </p>
      {error !== null && <p className="mt-2 text-sm text-danger">{error}</p>}
      <div className="mt-4 flex flex-wrap justify-end gap-2">
        <button ref={keep} type="button" className="btn" disabled={busy} onClick={leaveLocationDelete}>
          {t('Cancel')}
        </button>
        {inUse && (
          <button type="button" className="btn" disabled={busy} onClick={() => void archiveInstead()}>
            {t('Archive')}
          </button>
        )}
        <button type="button" className="btn btn-danger" disabled={busy} onClick={() => void deleteAsAsked()}>
          {inUse ? t('Detach and delete') : t('Delete')}
        </button>
      </div>
    </Modal>
  );
}
