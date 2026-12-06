'use client';

import { WorkLocation } from '@/lib/calendar/models';
import { catalogueActions, useCalendar } from '@/lib/store/calendar';

type Words = { t: (key: string) => string; n: (count: number, key: string) => string };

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

/** Deleting a place is a two-step conversation: the server refuses while shift templates point at it, and only… */
export function confirmDeleteLocation(words: Words, location: WorkLocation): void {
  if (!window.confirm(`${location.name} — ${words.t('Delete this? It cannot be undone.')}`)) return;

  void catalogueActions.deleteLocation(location.id, false, () => {
    if (window.confirm(inUseQuestion(words, location, useCalendar.getState().templates))) {
      void catalogueActions.deleteLocation(location.id, true);
    }
  });
}
