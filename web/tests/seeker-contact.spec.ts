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
const { contactOn, seekerApi } = await import('@/lib/api/gigs');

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
  about: 'Три года за баром.',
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

const drawn = (seeker: Seeker) => renderToStaticMarkup(createElement(SeekerCard, { seeker }));

describe('a card on the board of people looking for work', () => {
  it('offers to show the contact of somebody else, and shows none until asked', () => {
    const html = drawn(card({}));

    expect(html).toContain('Show contact');
    expect(html).not.toContain('tel:');
    expect(html).not.toContain('t.me/');
  });

  it('shows the reader their own contacts as the card has them', () => {
    const html = drawn(card({ is_me: true, phone: '+380 67 000 11 22', telegram: '@olya' }));

    expect(html).toContain('href="tel:+380 67 000 11 22"');
    expect(html).toContain('href="https://t.me/olya"');
    expect(html).not.toContain('Show contact');
  });

  it('shows one way of reaching somebody where that is all there is', () => {
    const html = drawn(card({ is_me: true, telegram: '@olya' }));

    expect(html).toContain('t.me/olya');
    expect(html).not.toContain('tel:');
    expect(html).not.toContain('Show contact');
  });
});

describe('the contacts a card arrives with', () => {
  it('are none where both are empty', () => {
    expect(contactOn({ phone: null, telegram: null })).toBeNull();
  });

  it('are whatever there is where either is given', () => {
    expect(contactOn({ phone: '+380', telegram: null })).toEqual({ phone: '+380', telegram: null });
    expect(contactOn({ phone: null, telegram: '@olya' })).toEqual({ phone: null, telegram: '@olya' });
  });
});

describe('asking for a contact', () => {
  const calls: { url: string; method: string | undefined; cache?: string }[] = [];

  beforeEach(() => {
    calls.length = 0;
    storage.set('shifter.session', JSON.stringify({ access_token: 'a', refresh_token: 'r' }));

    vi.stubGlobal('fetch', async (input: unknown, init?: { method?: string; cache?: string }) => {
      calls.push({ url: String(input), method: init?.method, cache: init?.cache });

      return new Response(JSON.stringify({ phone: '+380 67 000 11 22', telegram: null }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    });
  });

  it('is one request for one card, and reads nothing but that card', async () => {
    await expect(seekerApi.contact(7)).resolves.toEqual({ phone: '+380 67 000 11 22', telegram: null });

    expect(calls).toHaveLength(1);
    expect(calls[0].url).toBe('/shifter/v1/gigs/seekers/7/contact');
    expect(calls[0].method ?? 'GET').toBe('GET');
  });

  it('is asked past the copy of the app’s data kept for offline, which holds nobody’s number', async () => {
    await seekerApi.contact(7);

    // What the service worker leaves alone, neither storing the answer nor
    // giving an old one back.
    expect(calls[0].cache).toBe('no-store');
  });

  it('is not something the list does on anybody’s behalf', async () => {
    vi.stubGlobal('fetch', async (input: unknown) => {
      calls.push({ url: String(input), method: undefined });

      return new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } });
    });

    await seekerApi.list(null, '', 'any');

    expect(calls.map((call) => call.url)).toEqual(['/shifter/v1/gigs/seekers?employment=any']);
  });
});
