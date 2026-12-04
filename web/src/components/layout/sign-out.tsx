'use client';

import { useState } from 'react';
import { create } from 'zustand';

import { Modal } from '@/components/ui/modal';
import { authApi } from '@/lib/api/auth';
import { apiErrorMessage } from '@/lib/api/http';
import { useI18n } from '@/lib/i18n';
import { flushOffline, useCalendar } from '@/lib/store/calendar';

/** Here alone, or on every device at once. */
export type SignOutScope = 'here' | 'everywhere';

const useQuestion = create<{ asking: SignOutScope | null }>(() => ({ asking: null }));

/** Signs out and loads the sign-in page afresh, so nothing of the person is left in memory. */
async function leave(scope: SignOutScope): Promise<void> {
  if (scope === 'everywhere') await authApi.logoutEverywhere();
  else await authApi.logout();

  location.assign('/login');
}

/**
 * Every way out of the account comes through here. Days saved without a
 * network that have not gone yet would be left behind unseen, so the person is
 * asked first. `asked` means the question is on the screen and the answer is
 * the person's to give.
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
      // What could not go stays on this device as theirs, for the next time
      // they sign in here; nobody else's session sends it.
      if (send) await flushOffline();

      await leave(asking);
    } catch (caught) {
      setError(apiErrorMessage(caught));
      setBusy(false);
    }
  };

  return (
    <Modal open title={t('Sign out')} onClose={close}>
      <p className="text-[0.92rem]">
        {t('Days not yet saved on the server:')} {n(pending, 'days')}.{' '}
        {t('They stay on this device and go out the next time you sign in here.')}
      </p>
      {error !== null && <p className="mt-2 text-[0.85rem] text-danger">{error}</p>}
      <div className="mt-4 flex flex-wrap justify-end gap-2">
        <button type="button" className="btn" disabled={busy} onClick={() => void go(false)}>
          {t('Sign out anyway')}
        </button>
        <button type="button" className="btn btn-primary" disabled={busy} onClick={() => void go(true)}>
          {t('Send and sign out')}
        </button>
      </div>
    </Modal>
  );
}
