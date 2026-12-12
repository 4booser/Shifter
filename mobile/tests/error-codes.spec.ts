import { describe, expect, it, vi } from 'vitest';

vi.mock('expo-constants', () => ({ default: { expoConfig: { extra: {} } } }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));
vi.mock('expo-secure-store', () => ({
  getItem: () => null,
  setItem: () => undefined,
  getItemAsync: async () => null,
  setItemAsync: async () => undefined,
  deleteItemAsync: async () => undefined,
}));

import { ERROR_CODES } from '../../shared/errors';

const { CODED } = await import('@/lib/api');
const { UK } = await import('@/lib/i18n/uk');

/*
 * A refusal from the server is said by its code, in Russian or Ukrainian,
 * whatever English the server writes beside it. The codes are one list,
 * shared/errors.ts, which the server's tests hold to its own.
 */
describe('the server’s refusals, by their code', () => {
  const codes = Object.keys(ERROR_CODES);

  it.each(codes)('words «%s» in Russian and Ukrainian', (code) => {
    expect(CODED[code]?.trim()).toBeTruthy();
    expect(UK[CODED[code]]?.trim()).toBeTruthy();
  });

  it('knows no code the server does not send', () => {
    expect(Object.keys(CODED).filter((code) => !(code in ERROR_CODES))).toEqual([]);
  });
});
