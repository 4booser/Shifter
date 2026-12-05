'use client';

import { useEffect, useId, useLayoutEffect, useRef } from 'react';

import { useI18n } from '@/lib/i18n';
import { Icon } from './icon';

/** Wraps the native dialog element, which brings the backdrop, Escape handling, focus trapping and inertness of… */
export function Modal({
  open,
  title,
  wide = false,
  onClose,
  children,
}: {
  open: boolean;
  title: string;
  wide?: boolean;
  onClose: () => void;
  children: React.ReactNode;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  const { t } = useI18n();

  // Without this every modal in the app announces itself as "dialog" and nothing else — the heading is right…
  const titleId = useId();

  useEffect(() => {
    const dialog = ref.current;

    if (dialog === null) return;

    if (open && !dialog.open) dialog.showModal();
    if (!open && dialog.open) dialog.close();
  }, [open]);

  // A dialog that goes away while open — its owner stopped rendering it rather
  // than passing open={false} — is taken out of the page without being closed,
  // and then the browser never hands focus back and it lands on <body>.
  // Closed here, before the element leaves the page, focus returns to what
  // opened it. The close event this fires reaches no handler: the element is
  // already out of React's tree by the time it is dispatched.
  useLayoutEffect(() => {
    const dialog = ref.current;

    return () => {
      if (dialog?.open) dialog.close();
    };
  }, []);

  return (
    <dialog
      ref={ref}
      className={`modal ${wide ? 'is-wide' : ''}`}
      aria-labelledby={titleId}
      onClose={onClose}
      onClick={(event) => {
        // The backdrop is painted by the dialog itself, so a click on it
        // reports the dialog as the target.
        if (event.target === ref.current) onClose();
      }}
    >
      <div className="card flex max-h-[88vh] flex-col overflow-hidden shadow-(--shadow-lg)">
        <header className="flex items-center justify-between gap-2 border-b border-border px-5 py-3.5">
          <h2 id={titleId} className="min-w-0 text-[1.02rem] font-semibold [overflow-wrap:anywhere]">{title}</h2>
          <button type="button" className="btn btn-quiet btn-sm -mr-1.5 flex-none" onClick={onClose} aria-label={t('Close')}>
            <Icon name="close" size={16} />
          </button>
        </header>
        <div className="overflow-y-auto px-5 py-4">{children}</div>
      </div>
    </dialog>
  );
}
