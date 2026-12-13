/*
 * A refusal from the server is said by its code, in the reader's language,
 * whatever English the server writes beside it. The codes are one list,
 * shared/errors.ts, which the server's tests hold to its own.
 */
import { afterEach, describe, expect, it } from 'vitest';

import { ERROR_CODES } from '../../shared/errors';
import { CODED, HttpError, apiErrorMessage, apiErrorWithDetail } from '@/lib/api/http';
import { loadDictionary } from '@/lib/i18n';
import { DEFAULT_SETTINGS } from '@/lib/settings/settings';
import { useSettings } from '@/lib/settings/store';

import RU from '../src/lib/i18n/dictionaries.ru';
import UK from '../src/lib/i18n/dictionaries.uk';

const codes = Object.keys(ERROR_CODES);

/** The words a reader of the language is shown for a code: its own entry, or the phrase the page keeps for it. */
const wordsFor = (dictionary: Record<string, string>, code: string): string | undefined =>
  dictionary[code] ?? (code in CODED ? dictionary[CODED[code]] : undefined);

afterEach(() => {
  useSettings.setState({ settings: DEFAULT_SETTINGS });
});

describe('the server’s refusals, by their code', () => {
  it('has every one of them', () => {
    expect(codes.length).toBeGreaterThan(100);
    expect(codes).toContain('auth.login_taken');
    expect(codes).toContain('request.malformed');
  });

  it.each(codes)('words «%s» in Russian and Ukrainian', (code) => {
    expect(wordsFor(RU, code)?.trim()).toBeTruthy();
    expect(wordsFor(UK, code)?.trim()).toBeTruthy();
    expect(wordsFor(UK, code)).not.toBe(wordsFor(RU, code));
  });

  it('says a coded refusal in the reader’s language, however the server words it', async () => {
    await loadDictionary('ru');
    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, language: 'ru' } });

    const taken = new HttpError(409, 'User with this login already exists.', 'auth.login_taken');
    const reworded = new HttpError(409, 'That login belongs to somebody.', 'auth.login_taken');

    expect(apiErrorMessage(taken)).toBe('Такой логин уже занят.');
    expect(apiErrorMessage(reworded)).toBe('Такой логин уже занят.');

    await loadDictionary('uk');
    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, language: 'uk' } });

    expect(apiErrorMessage(taken)).toBe('Такий логін уже зайнятий.');
  });

  it('keeps the page’s own words for a refusal it already says, which name the field a shared code cannot', async () => {
    await loadDictionary('ru');
    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, language: 'ru' } });

    expect(apiErrorMessage(new HttpError(400, 'Title is required.', 'field.required'))).toBe('Укажите название.');
    expect(apiErrorMessage(new HttpError(400, 'Venue name is required, please.', 'field.required'))).toBe('Заполните обязательные поля.');
  });

  it('shows the server’s own words in English, and where the code is newer than the page', async () => {
    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, language: 'en' } });

    expect(apiErrorMessage(new HttpError(409, 'User with this login already exists.', 'auth.login_taken'))).toBe(
      'User with this login already exists.',
    );

    await loadDictionary('ru');
    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, language: 'ru' } });

    expect(apiErrorMessage(new HttpError(400, 'Something only a newer server says.', 'gig.newer_than_this'))).toBe(
      'Something only a newer server says.',
    );
  });

  it('keeps the field a webhook refusal names beside its translation, and nothing else', async () => {
    await loadDictionary('ru');
    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, language: 'ru' } });

    expect(apiErrorWithDetail(new HttpError(400, "'amount' is not a number.", 'webhook.payload_number'))).toBe(
      "Одно из полей — не число. ('amount' is not a number.)",
    );
    expect(apiErrorWithDetail(new HttpError(404, 'No such webhook endpoint.', 'webhook.missing'))).toBe(
      'Такого адреса для вебхука нет.',
    );

    useSettings.setState({ settings: { ...DEFAULT_SETTINGS, language: 'en' } });

    expect(apiErrorWithDetail(new HttpError(400, "'amount' is not a number.", 'webhook.payload_number'))).toBe(
      "'amount' is not a number.",
    );
  });
});
