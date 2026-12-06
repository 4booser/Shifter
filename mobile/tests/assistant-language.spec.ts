import { describe, expect, it, vi } from 'vitest';

/** Every request the assistant makes, as it leaves the app. */
const sent = vi.hoisted(() => [] as { path: string; body?: unknown }[]);

vi.mock('@/lib/api', () => ({
  api: async (path: string, init?: { body?: unknown }) => {
    sent.push({ path, body: init?.body });

    return {};
  },
}));
vi.mock('@/lib/i18n', () => ({ useLang: { getState: () => ({ lang: 'ua' }) } }));

import { assistant } from '@/lib/assistant';

/**
 * The question and the written-out period went without the app's language,
 * so the server answered in Russian whatever the app spoke.
 */
describe('the assistant is asked in the app’s language', () => {
  it('sends it with a question', async () => {
    await assistant.ask('Скільки я заробив?', '2026-12-01', '2026-12-31', '2026-12-06');

    expect(sent.at(-1)?.body).toMatchObject({ lang: 'ua' });
  });

  it('sends it with a report', async () => {
    await assistant.report('2026-12-01', '2026-12-31');

    expect(sent.at(-1)?.path).toContain('lang=ua');
  });
});
