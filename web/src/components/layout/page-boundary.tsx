'use client';

import { Component, ReactNode } from 'react';

import { useI18n } from '@/lib/i18n';
import { isChunkError, reloadForNewBuild } from '@/lib/diagnostics/crash';
import { reportCaughtError } from '@/lib/diagnostics/report';
import { Icon } from '@/components/ui/icon';

interface Props {
  children: ReactNode;
  /** The page's address: moving to another page starts it over. */
  resetKey: string;
}

interface State {
  error: unknown;
  failed: boolean;
}

/**
 * Catches whatever a page throws while it draws, inside the frame: the header
 * and the tab bar stay, so somebody can go elsewhere, and the place where the
 * page was says, in their language, that this part could not be shown. Without
 * it one widget that met an answer of the wrong shape took the whole screen
 * down to the framework's English error page, with no way out but back.
 */
export class PageBoundary extends Component<Props, State> {
  state: State = { error: null, failed: false };

  static getDerivedStateFromError(error: unknown): State {
    return { error, failed: true };
  }

  componentDidCatch(error: unknown): void {
    reportCaughtError(error);

    if (isChunkError(error)) reloadForNewBuild();
  }

  componentDidUpdate(previous: Props): void {
    if (previous.resetKey !== this.props.resetKey && this.state.failed) this.setState({ error: null, failed: false });
  }

  render(): ReactNode {
    return this.state.failed ? <PageCrashed /> : this.props.children;
  }
}

/** The plate in place of a page that could not be drawn. */
export function PageCrashed() {
  const { t } = useI18n();

  return (
    <section role="alert" className="card mx-auto mt-6 flex max-w-lg flex-col gap-3 p-5" data-testid="page-crashed">
      <div className="flex items-start gap-3">
        <Icon name="warn" size={20} className="mt-0.5 flex-none text-danger-read" />
        <div className="min-w-0">
          <h1 className="text-[1.05rem] font-bold">{t('This page could not be shown.')}</h1>
          <p className="field-hint mt-1">{t('The error has been reported. Your records are safe.')}</p>
        </div>
      </div>
      <div className="flex flex-wrap gap-2">
        <button type="button" className="btn btn-primary btn-sm" onClick={() => window.location.reload()}>
          <Icon name="repeat" size={13} />
          {t('Reload')}
        </button>
        <button type="button" className="btn btn-sm" onClick={() => window.history.back()}>
          <Icon name="chevron-left" size={13} />
          {t('Back')}
        </button>
      </div>
    </section>
  );
}
