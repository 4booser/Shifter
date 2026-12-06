'use client';

import { useI18n } from '@/lib/i18n';
import { Icon } from '@/components/ui/icon';

/**
 * In place of figures that could not be read: says so, says the records are
 * not gone, and offers to read again. Zeros or a first-run wizard in this
 * place told somebody with a year of shifts that the year had vanished.
 */
export function LoadFailed({ message, onRetry }: { message: string | null; onRetry: () => void }) {
  const { t } = useI18n();

  return (
    <section
      role="alert"
      className="card flex flex-col gap-3 border-danger/30 p-4 sm:flex-row sm:items-center"
      data-testid="load-failed"
    >
      <Icon name="warn" size={20} className="flex-none text-danger-read" />
      <div className="min-w-0 flex-1">
        <h2 className="text-[1rem] font-bold">{t('Could not load your data. Your records are safe.')}</h2>
        {message !== null && <p className="field-hint [overflow-wrap:anywhere]">{message}</p>}
      </div>
      <button type="button" className="btn btn-primary btn-sm flex-none self-start sm:self-center" onClick={onRetry}>
        <Icon name="repeat" size={13} />
        {t('Try again')}
      </button>
    </section>
  );
}
