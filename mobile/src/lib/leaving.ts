import { Alert, Platform } from 'react-native';

import { t } from '@/lib/i18n';
import { useOutbox } from '@/store/outbox';

/**
 * Asks before signing out of a phone that still holds edits the server does
 * not have: waiting for the network, or turned down by it and kept for the
 * person to look at. Signing out takes both off the phone, so the person
 * chooses: send them first, or go without them. Sending first and still not
 * getting them all out asks again, with what is left.
 */
export async function askBeforeLeaving(leave: () => Promise<void>): Promise<void> {
  const outbox = useOutbox.getState();

  // The count is only true once the queue has been read off the disk.
  await outbox.hydrate();

  const { pending, turnedDown } = useOutbox.getState();
  const waiting = pending.length + turnedDown.length;

  if (waiting === 0) {
    await leave();

    return;
  }

  const said = `${t('Ещё не дошли до сервера изменений:')} ${waiting}. ${t('Если выйти без них, они пропадут с этого телефона.')}`;

  // The browser build has no buttons to offer beyond yes and no.
  if (Platform.OS === 'web') {
    if (globalThis.confirm?.(said) === true) await leave();

    return;
  }

  // The ones turned down go again with the rest: the server may take them
  // now, and if it does not they are still here to be asked about.
  const send = () =>
    useOutbox.getState().turnedDown.length > 0 ? useOutbox.getState().retryRefused() : useOutbox.getState().flush();

  Alert.alert(t('Выйти из аккаунта?'), said, [
    { text: t('Отмена'), style: 'cancel' },
    {
      text: t('Отправить и выйти'),
      onPress: () => {
        void send().then(() => askBeforeLeaving(leave));
      },
    },
    { text: t('Выйти без них'), style: 'destructive', onPress: () => void leave() },
  ]);
}
