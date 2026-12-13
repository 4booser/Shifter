'use client';

import type * as Wire from '@/lib/api/schema';

import { api } from './http';

export type WebhookKind = 'sales' | 'hours' | 'both';
export type DeliveryStatus = 'applied' | 'duplicate' | 'rejected' | 'failed' | 'empty';

export interface Webhook extends Omit<Wire.WebhookDto, 'kind'> {
  kind: WebhookKind;
}

export interface WebhookSave extends Omit<Wire.WebhookSaveDto, 'kind'> {
  kind: WebhookKind;
}

export interface Delivery extends Omit<Wire.DeliveryDto, 'status'> {
  status: DeliveryStatus;
}

export interface IngestResult extends Omit<Wire.IngestResultDto, 'status'> {
  status: 'applied' | 'duplicate' | 'preview' | 'empty';
}

const HOOKS = '/shifter/v1/webhooks';

export const webhookApi = {
  list: () => api<Webhook[]>(HOOKS),
  create: (request: WebhookSave) => api<Webhook>(HOOKS, { body: request }),
  update: (id: number, request: WebhookSave) =>
    api<Webhook>(`${HOOKS}/${id}`, { method: 'PUT', body: request }),
  rotate: (id: number) => api<Webhook>(`${HOOKS}/${id}/token`, { method: 'POST', body: {} }),
  remove: (id: number) => api<void>(`${HOOKS}/${id}`, { method: 'DELETE' }),
  deliveries: (id: number) => api<Delivery[]>(`${HOOKS}/${id}/deliveries`),
  replay: (deliveryId: number) =>
    api<IngestResult>(`${HOOKS}/deliveries/${deliveryId}/replay`, { method: 'POST', body: {} }),
  /** The body goes up as the raw text the person typed, not as an object: it is somebody else's JSON, and… */
  test: (id: number, body: string, apply: boolean) =>
    api<IngestResult>(`${HOOKS}/${id}/test?apply=${apply}`, { rawBody: body }),
};
