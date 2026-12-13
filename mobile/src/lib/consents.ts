import { Alert } from 'react-native';

import { api, ApiError } from '@/lib/api';
import type * as Wire from '@/lib/api-schema';
import { t } from '@/lib/i18n';

/**
 * ConsentsDto: what this account has agreed may leave for an outside service.
 * model_wording is the brief and the assistant worded by the outside model,
 * off unless asked for; photo_reading is a photographed rota or receipt read
 * by the outside reader, off until agreed to; the two *_available say whether
 * this server has the model, and reads photos, at all.
 */
export type Consents = Wire.ConsentsDto;

const BASE = '/shifter/v1/account/consents';

export const consents = {
  get: () => api<Consents>(BASE),

  /** One left out stays as it is. */
  set: (change: Partial<Wire.ConsentsBody>) =>
    api<Consents>(BASE, { method: 'PUT', body: change }),
};

/** The server's answer to a photo from an account that has not agreed to it being read outside. */
export const needsPhotoConsent = (caught: unknown): boolean =>
  caught instanceof ApiError && caught.code === 'consent.photo';

/**
 * The question a photo raises, asked where the photo is: reading one cannot
 * work without an outside service, so the action that needs the answer asks
 * for it instead of failing without a word. True once agreed and saved.
 */
export const askPhotoConsent = (): Promise<boolean> =>
  new Promise((resolve) => {
    // On Android the alert is dismissed after either button too, and the save
    // behind «Согласен» is still on its way then: the dismissal must not answer
    // for it, or the photo is dropped although consent was given.
    let answered = false;

    Alert.alert(
      t('Фото прочитает внешний сервис'),
      t('Он получит картинку, без того, где, когда и на что она снята, а для графика ещё имя или инициалы, по которым ищется ваша строка. Вернёт прочитанное. Shifter копию не хранит. Согласие даётся один раз для аккаунта, отозвать его можно в настройках.'),
      [
        {
          text: t('Не сейчас'),
          style: 'cancel',
          onPress: () => {
            answered = true;
            resolve(false);
          },
        },
        {
          text: t('Согласен'),
          onPress: () => {
            answered = true;
            void consents
              .set({ photo_reading: true })
              .then(() => resolve(true))
              .catch(() => {
                // Agreed, but not saved: said, rather than a button that did nothing.
                Alert.alert(t('Согласие не сохранилось'), t('Проверьте связь и попробуйте ещё раз.'));
                resolve(false);
              });
          },
        },
      ],
      {
        cancelable: true,
        onDismiss: () => {
          if (!answered) resolve(false);
        },
      },
    );
  });
