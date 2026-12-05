'use client';

import Link from 'next/link';

import { Icon } from '@/components/ui/icon';

/** What a tab says before it has anything to say. */
export function Empty({
  icon,
  title,
  children,
  action,
  after,
  room = true,
}: {
  icon: string;
  title: string;
  children: React.ReactNode;
  /** The one thing worth doing from here. A link, or a button that does it. */
  action?: { label: string; href?: string; onClick?: () => void };
  /** A quieter line under the action, for what can wait. */
  after?: React.ReactNode;
  /** Whether to stand in a block of its own height. A page whose filters already fill the first screen wants the card and not the room around it. */
  room?: boolean;
}) {
  return (
    /* In a block with room, not clinging to the top of one. */
    /* One column no wider than the block it stands in: at the largest text size
       on a phone the card grew to its button's width and took the page past
       the edge of the screen. */
    <div className={`grid grid-cols-1 place-items-center ${room ? 'min-h-[24rem]' : ''}`}>
    <div className="card reveal flex w-full min-w-0 flex-col items-center gap-2 p-6 text-center sm:p-8">
      <span className="grid size-11 place-items-center rounded-full bg-(--accent-soft) text-(--accent-read)">
        <Icon name={icon} size={20} />
      </span>

      <p className="text-[1.02rem] font-bold">{title}</p>
      <p className="field-hint max-w-[34rem]">{children}</p>

      {action !== undefined &&
        (action.href !== undefined ? (
          <Link href={action.href} className="btn btn-primary mt-1.5 max-w-full whitespace-normal">
            {action.label}
          </Link>
        ) : (
          <button type="button" className="btn btn-primary mt-1.5 max-w-full whitespace-normal" onClick={action.onClick}>
            {action.label}
          </button>
        ))}

      {after}
    </div>
    </div>
  );
}
