'use client';

import Link from 'next/link';
import { RefObject, useCallback, useEffect, useState } from 'react';

import { useEscape } from '@/lib/a11y';

import { useI18n } from '@/lib/i18n';
import { Icon } from '@/components/ui/icon';

import { MORE, isHere } from './nav';

/** The groups under «More», as links: the same list in the header's dropdown and in the phone's sheet. */
export function MoreList({ pathname, onPick }: { pathname: string; onPick: () => void }) {
  const { t } = useI18n();

  return (
    <>
      {MORE.map((group) => (
        <div key={group.head} className="py-1">
          <span className="block px-3.5 pb-1 pt-1.5 text-[0.7rem] font-semibold uppercase tracking-wide text-muted">
            {t(group.head)}
          </span>
          {group.items.map((item) => {
            const here = isHere(pathname, item.href);

            return (
              <Link
                key={item.href}
                href={item.href}
                aria-current={here ? 'page' : undefined}
                className={`flex min-h-11 items-center gap-2.5 px-3.5 py-2 text-[0.9rem] hover:bg-surface-2 ${
                  here ? 'font-semibold text-(--accent-read)' : ''
                }`}
                onClick={onPick}
              >
                <Icon name={item.icon} size={16} className={here ? '' : 'text-muted'} />
                {t(item.label)}
              </Link>
            );
          })}
        </div>
      ))}
    </>
  );
}

/**
 * Closes a popover on a press anywhere outside it.
 *
 * Not a full-screen layer under the popover, as the account menu has: the
 * header and the tab bar both blur what is behind them, and a blurred box is
 * the containing block of every fixed element inside it, so a layer meant to
 * cover the screen covered only the bar it was drawn in.
 */
export function useOutside(open: boolean, refs: RefObject<HTMLElement | null>[], onClose: () => void): void {
  useEffect(() => {
    if (!open) return;

    const press = (event: PointerEvent) => {
      const target = event.target as Node;

      if (refs.some((ref) => ref.current?.contains(target) === true)) return;

      onClose();
    };

    document.addEventListener('pointerdown', press);

    return () => document.removeEventListener('pointerdown', press);
  }, [open, refs, onClose]);
}

/** Open or shut, the way both bars' «More» behave: Escape, a press outside, or a new page shuts it. */
export function useMore(pathname: string, refs: RefObject<HTMLElement | null>[]) {
  const [open, setOpen] = useState(false);
  const close = useCallback(() => setOpen(false), []);

  useEscape(open, close);
  useOutside(open, refs, close);

  // A page changed under it — by a link in it or by the back button — and it
  // goes with the page it was opened over.
  useEffect(close, [pathname, close]);

  return { open, toggle: () => setOpen((state) => !state), close };
}
