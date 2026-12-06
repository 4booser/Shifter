import { Alert, Platform } from 'react-native';

import { t } from '@/lib/i18n';
import { useOutbox } from '@/store/outbox';

/**
 * Asks before signing out of a phone that still holds edits it could not
 * send. Signing out takes them off the phone, so the person chooses: send them
 * first, or go without them. Sending first and still not getting them all out
 * asks again, with what is left.
 */
export function askBeforeLeaving(leave: () => Promise<void>): void {
  const waiting = useOutbox.getState().pending.length;

  if (waiting === 0) {
    void leave();

    return;
  }

  const said = `${t('Ещё не дошли до сервера изменений:')} ${waiting}. ${t('Если выйти без них, они пропадут с этого телефона.')}`;

  // The browser build has no buttons to offer beyond yes and no.
  if (Platform.OS === 'web') {
    if (globalThis.confirm?.(said) === true) void leave();

    return;
  }

  Alert.alert(t('Выйти из аккаунта?'), said, [
    { text: t('Отмена'), style: 'cancel' },
    {
      text: t('Отправить и выйти'),
      onPress: () => {
        void useOutbox
          .getState()
          .flush()
          .then(() => askBeforeLeaving(leave));
      },
    },
    { text: t('Выйти без них'), style: 'destructive', onPress: () => void leave() },
  ]);
}
