import type * as Wire from '@/lib/api/schema';

import { api } from './http';

/**
 * ConsentsDto: what this account has agreed may leave for an outside service.
 * model_wording is the brief and the assistant worded by the outside model,
 * off unless asked for; photo_reading a photographed rota or receipt read by
 * the outside reader, off until agreed to; the two *_available say whether
 * this server has the model, and reads photos, at all.
 */
export type Consents = Wire.ConsentsDto;

const BASE = '/shifter/v1/account/consents';

export const consentsApi = {
  get: () => api<Consents>(BASE, { fresh: true }),

  /** One left out stays as it is. */
  set: (change: Partial<Wire.ConsentsBody>) =>
    api<Consents>(BASE, { method: 'PUT', body: change }),
};
