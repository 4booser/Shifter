import { ApiError } from '@/lib/api';
import { t, tf } from '@/lib/i18n';

/**
 * «Посмотреть на примере»: an account filled with a month of somebody else's
 * shifts, opened by a press and swept by the server a day later. The address
 * is DemoController.cs's own, and a test holds the two together.
 */
export const DEMO_PATH = '/shifter/v1/demo';

/**
 * What to say when no example opened.
 *
 * The server allows five a quarter of an hour from one address and answers
 * the sixth with its sign-in lock code, whose own sentence is about a password
 * tried too often — true of the login form, nonsense under this button.
 */
export function demoRefusal(caught: unknown): string {
  if (caught instanceof ApiError && caught.status === 429) {
    const minutes = Math.max(1, Math.ceil((caught.retryAfter ?? 15 * 60) / 60));

    return tf('С этого адреса примеров уже открыли много. Новый откроется через {minutes} мин.', { minutes });
  }

  return caught instanceof Error && caught.message !== '' ? caught.message : t('Пример не открылся. Попробуйте ещё раз.');
}
