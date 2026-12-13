import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('@/lib/i18n', () => ({
  useI18n: () => ({ t: (key: string) => key, n: (count: number) => `${count}`, lang: 'en' }),
}));
vi.mock('@/lib/settings/money', () => ({ useMoney: () => ({ format: (value: number) => `${value}` }) }));

const storage = new Map<string, string>();

vi.stubGlobal('localStorage', {
  getItem: (key: string) => storage.get(key) ?? null,
  setItem: (key: string, value: string) => void storage.set(key, value),
  removeItem: (key: string) => void storage.delete(key),
});

const { SeekerCard } = await import('@/components/gigs/seekers');
const { ReportModal, hiddenAnyway } = await import('@/components/gigs/report');
const { HttpError } = await import('@/lib/api/http');
const { REPORT_REASONS, moderationApi } = await import('@/lib/api/gigs');

import type { Seeker } from '@/lib/api/gigs';

const card = (over: Partial<Seeker>): Seeker => ({
  id: 7,
  user_id: 70,
  name: 'Оля Бармен',
  avatar_kind: null,
  avatar_data: null,
  categories: ['bartender'] as Seeker['categories'],
  employment: 'any',
  city: 'Київ',
  about: null,
  availability: null,
  pay_amount: null,
  pay_period: null,
  phone: null,
  telegram: null,
  is_active: true,
  is_me: false,
  worker_rating: null,
  worker_count: 0,
  updated_at: new Date().toISOString(),
  hidden: false,
  ...over,
});

describe('a way to complain on the board', () => {
  it('is on somebody else’s card and not on the reader’s own', () => {
    expect(renderToStaticMarkup(createElement(SeekerCard, { seeker: card({}) }))).toContain('Report or hide');
    expect(renderToStaticMarkup(createElement(SeekerCard, { seeker: card({ is_me: true }) }))).not.toContain('Report or hide');
  });

  it('offers the short list of reasons and the choice to hide the person', () => {
    const html = renderToStaticMarkup(
      createElement(ReportModal, {
        target: { kind: 'gig', id: 3 },
        title: 'Бармен на вечер',
        onClose: () => undefined,
        onDone: () => undefined,
      }),
    );

    for (const reason of REPORT_REASONS) expect(html).toContain(reason.label);
    expect(html).toContain('Hide this person');
    // Nothing chosen yet, nothing to send.
    expect(html).toMatch(/<button[^>]*disabled[^>]*>Send the complaint<\/button>/);
  });
});

describe('a complaint made twice', () => {
  it('still counts the person as hidden when hiding was asked for', () => {
    const twice = new HttpError(409, 'You already reported this.', 'gig.reported');

    expect(hiddenAnyway(twice, true)).toBe(true);
    expect(hiddenAnyway(twice, false)).toBe(false);
    expect(hiddenAnyway(new HttpError(404, 'Gig does not exist.'), true)).toBe(false);
  });
});

describe('what a complaint sends', () => {
  const calls: { url: string; method: string | undefined; body: unknown }[] = [];

  beforeEach(() => {
    calls.length = 0;
    storage.set('shifter.session', JSON.stringify({ access_token: 'a', refresh_token: 'r' }));

    vi.stubGlobal('fetch', async (input: unknown, init?: { method?: string; body?: string }) => {
      calls.push({ url: String(input), method: init?.method, body: init?.body ? JSON.parse(init.body) : null });

      return new Response(JSON.stringify({ id: 1, blocked: true }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    });
  });

  it('names a listing from its public page by the slug, never by an id it was not shown', async () => {
    await moderationApi.report({ kind: 'gig', slug: 'abcdefghjkmn' }, { reason: 'fraud', text: null, block: true });

    expect(calls).toHaveLength(1);
    expect(calls[0].url).toBe('/shifter/v1/gigs/reports');
    expect(calls[0].method).toBe('POST');
    expect(calls[0].body).toEqual({ kind: 'gig', slug: 'abcdefghjkmn', reason: 'fraud', text: null, block: true });
  });

  it('hides a card by its id', async () => {
    await moderationApi.block({ kind: 'seeker', id: 7 });

    expect(calls[0].url).toBe('/shifter/v1/gigs/blocks');
    expect(calls[0].body).toEqual({ kind: 'seeker', id: 7 });
  });
});
