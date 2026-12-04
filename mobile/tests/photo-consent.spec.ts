import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * The question a photo raises on the phone. Android closes the alert after
 * either button as well, and calls the dismissal for it: the answer has to be
 * the button's, not the dismissal's, or a consent that was given and saved
 * still drops the photo it was asked for.
 */

type Button = { text: string; onPress?: () => void };
type Options = { onDismiss?: () => void };

const native = vi.hoisted(() => ({
  shown: [] as { buttons: Button[]; options: Options }[],
  save: { resolve: (_: unknown) => {}, reject: (_: unknown) => {} },
}));

vi.mock('react-native', () => ({
  Alert: {
    alert: (_title: string, _body: string, buttons: Button[] = [], options: Options = {}) => {
      native.shown.push({ buttons, options });
    },
  },
}));

vi.mock('@/lib/api', () => ({
  ApiError: class ApiError extends Error {},
  api: vi.fn(
    () =>
      new Promise((resolve, reject) => {
        native.save.resolve = resolve;
        native.save.reject = reject;
      }),
  ),
}));

vi.mock('@/lib/i18n', () => ({ t: (key: string) => key }));

const { askPhotoConsent } = await import('@/lib/consents');

const press = (label: string) => {
  const alert = native.shown.at(-1);
  alert?.buttons.find((button) => button.text === label)?.onPress?.();

  return alert;
};

describe('asking to read a photo', () => {
  beforeEach(() => {
    native.shown.length = 0;
  });

  it('answers yes once the consent is saved, although the alert was dismissed while it was saving', async () => {
    const answer = askPhotoConsent();
    const alert = press('Согласен');

    // What Android does next, before the save has come back.
    alert?.options.onDismiss?.();
    native.save.resolve({ photo_reading: true });

    await expect(answer).resolves.toBe(true);
  });

  it('answers no when the save fails', async () => {
    const answer = askPhotoConsent();

    press('Согласен');
    native.save.reject(new Error('offline'));

    await expect(answer).resolves.toBe(false);
  });

  it('answers no to «Не сейчас» and to the alert closed without a button', async () => {
    const declined = askPhotoConsent();

    press('Не сейчас');
    await expect(declined).resolves.toBe(false);

    const closed = askPhotoConsent();

    native.shown.at(-1)?.options.onDismiss?.();
    await expect(closed).resolves.toBe(false);
  });
});
