'use client';

import Link from 'next/link';
import { useEffect, useState } from 'react';

import { rosterApi } from '@/lib/api/roster';
import { useI18n } from '@/lib/i18n';
import { Icon } from '@/components/ui/icon';

/**
 * The way into a schedule written for people with no account. It stands on
 * the page of the team's own schedule, which every member reaches with an
 * account of their own, so it says in a line who it is for and that nothing
 * from it reaches anybody's calendar: under its old name, «a schedule for a
 * team», it read as the way to share the team's schedule shown below it.
 * Where the person keeps schedules already, it names them.
 */
export function RosterEntry() {
  const { t } = useI18n();
  const [titles, setTitles] = useState<string[]>([]);

  useEffect(() => {
    let live = true;

    // Only a nicety: without the list the card is the same way in.
    void rosterApi
      .list()
      .then((list) => {
        if (live) setTitles(list.map((roster) => roster.title));
      })
      .catch(() => undefined);

    return () => {
      live = false;
    };
  }, []);

  return (
    <Link href="/roster" className="card flex items-center gap-3 p-3 hover:bg-surface-2">
      <span className="grid size-9 flex-none place-items-center rounded-full bg-(--accent-soft) text-(--accent-read)">
        <Icon name="calendar" size={17} />
      </span>
      <span className="min-w-0 flex-1">
        <span className="block text-[0.92rem] font-bold">{t('Schedule by link')}</span>
        <span className="field-hint block">
          {t('You write the month for everybody and drop one link in the chat. Nobody needs an account, and nothing reaches anybody’s own calendar.')}
        </span>
        {titles.length > 0 && (
          <span className="field-hint block truncate font-semibold">
            {t('Your schedules')}: {titles.join(' · ')}
          </span>
        )}
      </span>
      <Icon name="chevron-right" size={16} className="flex-none text-muted" />
    </Link>
  );
}
