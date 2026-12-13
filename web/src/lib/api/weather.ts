'use client';

import type * as Wire from '@/lib/api/schema';

import { api } from './http';

const API = '/shifter/v1/weather';

/** Somebody's own record read against the sky over their own place. Percent is signed: −18 means wet days ran eighteen per cent lower. */
export type WeatherEffect = Wire.PlaceWeatherDto;

export const weatherApi = {
  effect: (today: string) =>
    api<Wire.WeatherEffectDto>(`${API}/effect?today=${today}`),
};
