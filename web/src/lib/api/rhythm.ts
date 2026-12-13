import type * as Wire from '@/lib/api/schema';

import { api } from './http';

export type RestWindow = Wire.RestWindowDto;

export type RestRead = Wire.RestWindowsDto;

export type FatigueVerdict = Wire.FatigueDto;

export const rhythmApi = {
  rest: (from: string, to: string) =>
    api<RestRead>(`/shifter/v1/rhythm/rest?from=${from}&to=${to}`),

  /** 204 (undefined) means «too little data», which is an answer, not an error. */
  fatigue: () => api<FatigueVerdict | undefined>('/shifter/v1/rhythm/fatigue'),
};
