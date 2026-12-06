import { beforeEach, describe, expect, it, vi } from 'vitest';

import { apiBlob } from '@/lib/api/http';
import { paperLang, papersApi } from '@/lib/api/papers';

/**
 * The papers in the reader's language.
 *
 * The site asked for a Ukrainian statement with «ua», a code the server did
 * not know, and every statement and CSV came back in Russian. The server reads
 * «uk»; the site now says it, and only it or «ru».
 */

vi.mock('@/lib/api/http', async (original) => ({
  ...(await original<typeof import('@/lib/api/http')>()),
  apiBlob: vi.fn(async () => new Blob()),
}));

const pulled = vi.mocked(apiBlob);

beforeEach(() => pulled.mockClear());

describe('the language of the papers', () => {
  it('is Ukrainian for anything but Russian', () => {
    expect(paperLang('ru')).toBe('ru');
    expect(paperLang('uk')).toBe('uk');
    // An English interface still hands over a Ukrainian paper.
    expect(paperLang('en')).toBe('uk');
  });

  it('reaches the server as a code it reads', async () => {
    await papersApi.incomePdf('2026-11-01', '2026-11-30', paperLang('uk'));
    await papersApi.accountantCsv('2026-11-01', '2026-11-30', paperLang('en'));
    await papersApi.incomePdf('2026-11-01', '2026-11-30', paperLang('ru'));

    const langs = pulled.mock.calls.map(([path]) => new URL(path, 'https://x').searchParams.get('lang'));

    expect(langs).toEqual(['uk', 'uk', 'ru']);
  });
});
