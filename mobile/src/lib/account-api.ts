import { api } from '@/lib/api';
import type * as Wire from '@/lib/api-schema';
import { AUTH_COLOURS } from '@/lib/auth-session';

/**
 * The account's calls the palette makes, under the names the site gives them,
 * so store/palette.ts reads line for line like web/src/lib/settings/palette.ts
 * and the test that holds the two together has nothing to explain away.
 */
export const accountApi = {
  get: () => api<Pick<Wire.ProfileDto, 'colour_presets'>>('/shifter/v1/account'),
  /** The palette this person saved to reuse, kept on the account. */
  setColours: (colours: string[]) =>
    api<Wire.PresetsDto>(AUTH_COLOURS, { method: 'PUT', body: { colours } }),
};
