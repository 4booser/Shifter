'use client';

import { useEffect, useState } from 'react';

import { calendarApi } from '@/lib/api/calendar';
import { teamApi } from '@/lib/api/team';
import { WorkLocation } from '@/lib/calendar/models';
import { useI18n } from '@/lib/i18n';
import { placeChoices } from '@/lib/team-admin';

/**
 * Which of your own places this team is. Bound, the crew sees only that
 * place's shifts — on the rota, in the hours, in what is shared and in the
 * pooled tips. Unbound, it sees every place, and says so.
 */
export function TeamPlace({
  teamId,
  bound,
  busy,
  run,
}: {
  teamId: number;
  bound: number | null;
  busy: boolean;
  run: (call: Promise<unknown>) => void;
}) {
  const { t } = useI18n();
  const [places, setPlaces] = useState<WorkLocation[] | null>(null);

  useEffect(() => {
    void calendarApi
      .locations()
      .then(setPlaces)
      .catch(() => setPlaces([]));
  }, []);

  const choices = placeChoices(places ?? [], bound);

  return (
    <div className="mt-3 flex flex-col gap-1">
      <label className="field-label" htmlFor={`team-place-${teamId}`}>
        {t('This team is my place')}
      </label>
      <select
        id={`team-place-${teamId}`}
        className="field-input"
        value={bound ?? ''}
        disabled={busy || places === null}
        onChange={(event) =>
          run(teamApi.setPlace(teamId, event.target.value === '' ? null : Number(event.target.value)))
        }
      >
        <option value="">{t('Every place')}</option>
        {choices.map((place) => (
          <option key={place.id} value={place.id}>
            {place.name}
          </option>
        ))}
      </select>
      <p className="field-hint">
        {bound === null
          ? t('The crew sees your shifts from every place. Pick the one this team is, and the others stay yours.')
          : t('The crew sees only the shifts of this place: on the rota, in the hours and in the pooled tips.')}
      </p>
    </div>
  );
}
