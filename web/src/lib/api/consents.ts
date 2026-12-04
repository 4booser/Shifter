import { api } from './http';

/** Mirrors ConsentsDto: what this account has agreed may leave for an outside service. */
export interface Consents {
  /** The brief and the assistant worded by the outside model. Off unless asked for. */
  model_wording: boolean;
  /** A photographed rota or receipt read by the outside reader. Off until agreed to. */
  photo_reading: boolean;
  /** Whether this server has the model at all. */
  model_available: boolean;
  /** Whether this server reads photos at all. */
  photo_available: boolean;
}

const BASE = '/shifter/v1/account/consents';

export const consentsApi = {
  get: () => api<Consents>(BASE, { fresh: true }),

  /** One left out stays as it is. */
  set: (change: { model_wording?: boolean; photo_reading?: boolean }) =>
    api<Consents>(BASE, { method: 'PUT', body: change }),
};
