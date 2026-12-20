'use client';

import type { ReactNode } from 'react';

import type { RosterPosition } from '@/lib/api/roster';
import { useI18n } from '@/lib/i18n';
import { togglePosition } from '@/lib/roster/people';

/**
 * A person's positions, any number of them. The order they are picked in is
 * the order they hold them: the first is the main one, the one the schedule
 * lists them under, and it says so on its chip. «No position» lets them all go.
 */
export function PositionChips({
  ids,
  positions,
  label,
  small = false,
  onChange,
  children,
}: {
  ids: number[];
  positions: RosterPosition[];
  /** The group's name for a screen reader. */
  label: string;
  small?: boolean;
  onChange: (ids: number[]) => void;
  /** More chips at the end, such as one that makes a position. */
  children?: ReactNode;
}) {
  const { t } = useI18n();
  const size = small ? '!px-2 !text-2xs' : '!text-xs';
  const ordered = [...positions].sort((one, two) => one.id - two.id);

  return (
    <div className="flex flex-wrap gap-1.5" role="group" aria-label={label}>
      <button
        type="button"
        className={`chip max-w-full ${size} ${ids.length === 0 ? 'chip-accent' : 'hover:bg-surface-2'}`}
        aria-pressed={ids.length === 0}
        onClick={() => onChange([])}
      >
        {t('No position')}
      </button>
      {ordered.map((position) => {
        const chosen = ids.includes(position.id);
        const main = ids[0] === position.id && ids.length > 1;

        return (
          <button
            key={position.id}
            type="button"
            className={`chip max-w-full ${size} ${chosen ? 'chip-accent' : 'hover:bg-surface-2'}`}
            aria-pressed={chosen}
            onClick={() => onChange(togglePosition(ids, position.id))}
          >
            <span className="min-w-0 truncate">{position.name}</span>
            {main && <span className="flex-none font-normal opacity-80">· {t('main')}</span>}
          </button>
        );
      })}
      {children}
    </div>
  );
}
