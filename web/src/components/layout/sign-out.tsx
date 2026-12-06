'use client';

import { useState } from 'react';
import { create } from 'zustand';

import { Modal } from '@/components/ui/modal';
import { authApi } from '@/lib/api/auth';
import { apiErrorMessage } from '@/lib/api/http';
import { useI18n } from '@/lib/i18n';
import { flushOffline, useCalendar } from '@/lib/store/calendar';
import { offlineQueue } from '@/lib/store/offline';

/** Here alone, or on every device at once. */
export type SignOutScope = 'here' | 'everywhere';

const useQuestion = create<{ asking: SignOutScope | null }>(() => ({ asking: null }));

/**
 * Signs out and loads the sign-in page afresh, so nothing of the person is
 * left in memory. `letGo` takes what the person chose to leave behind, once
 * the server has let them go: a sign-out everywhere that could not reach it
 * leaves them signed in, and their days with them.
 */
async function leave(scope: SignOutScope, letGo?: () => Promise<void>): Promise<void> {
  if (scope === 'everywhere') await authApi.logoutEverywhere(letGo);
  else await authApi.logout(letGo);

  location.assign('/login');
}

/**
 * Every way out of the account comes through here. Signing out takes the
 * person off this device, days saved without a network that have not gone yet
 * among them, so the person is asked first: send them, or go without them.
 * `asked` means the question is on the screen and the answer is the person's
 * to give.
 */
export async function signOut(scope: SignOutScope): Promise<'left' | 'asked'> {
  if (useCalendar.getState().pendingOffline > 0) {
    useQuestion.setState({ asking: scope });

    return 'asked';
  }

  await leave(scope);

  return 'left';
}

/** The question itself, shown by the shell over whatever page asked it. */
export function SignOutQuestion() {
  const asking = useQuestion((state) => state.asking);
  const pending = useCalendar((state) => state.pendingOffline);
  const { t, n } = useI18n();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (asking === null) return null;

  const close = () => {
    if (busy) return;

    setError(null);
    useQuestion.setState({ asking: null });
  };

  const go = async (send: boolean) => {
    setBusy(true);
    setError(null);

    try {
      if (send) {
        // Turned-down days too: a day kept is a day left behind.
        await flushOffline({ byHand: true });

        // Not everything went: the question stays, with what is left, rather
        // than the days going with the person who thought they were sent.
        if (useCalendar.getState().pendingOffline > 0) {
          setError(t('Not all of them went. Try again, or sign out without them.'));
          setBusy(false);

          return;
        }

        await leave(asking);
      } else {
        await leave(asking, () => offlineQueue.forget());
      }
    } catch (caught) {
      setError(apiErrorMessage(caught));
      setBusy(false);
    }
  };

  return (
    <Modal open title={t('Sign out')} onClose={close}>
      <p className="text-[0.92rem]">
        {t('Days not yet saved on the server:')} {n(pending, 'days')}.{' '}
        {t('Signing out without them removes them from this device.')}
      </p>
      {error !== null && <p className="mt-2 text-[0.85rem] text-danger">{error}</p>}
      <div className="mt-4 flex flex-wrap justify-end gap-2">
        <button type="button" className="btn" disabled={busy} onClick={() => void go(false)}>
          {t('Sign out without them')}
        </button>
        <button type="button" className="btn btn-primary" disabled={busy} onClick={() => void go(true)}>
          {t('Send and sign out')}
        </button>
      </div>
    </Modal>
  );
}
