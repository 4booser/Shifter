import { beforeEach, describe, expect, it, vi } from 'vitest';

import { isChunkError, reloadForNewBuild } from '@/lib/diagnostics/crash';

/*
 * A tab opened before a deploy asks for code the new build no longer has. One
 * reload brings the new build; a second missing chunk right after it means a
 * reload does not help, and the page shows the crash instead of looping.
 */

function storage(): Storage {
  const held = new Map<string, string>();

  return {
    getItem: (key: string) => held.get(key) ?? null,
    setItem: (key: string, value: string) => void held.set(key, value),
    removeItem: (key: string) => void held.delete(key),
    key: (index: number) => [...held.keys()][index] ?? null,
    get length() {
      return held.size;
    },
  } as unknown as Storage;
}

let reload: ReturnType<typeof vi.fn>;

beforeEach(() => {
  reload = vi.fn();
  vi.stubGlobal('sessionStorage', storage());
  vi.stubGlobal('window', { location: { reload } });
});

describe('a missing chunk', () => {
  it.each([
    Object.assign(new Error('Loading chunk 13613 failed.'), { name: 'ChunkLoadError' }),
    new Error('Failed to load chunk /_next/static/chunks/1bbi3zpp9i_qp.js from module 13613'),
    new TypeError('Failed to fetch dynamically imported module: https://shifter.ink/_next/static/chunks/a.js'),
  ])('is told from other errors: %s', (error) => {
    expect(isChunkError(error)).toBe(true);
  });

  it.each([new TypeError("Cannot read properties of undefined (reading 'length')"), 'Failed to load chunk', null])(
    'is not every error: %s',
    (error) => {
      expect(isChunkError(error)).toBe(false);
    },
  );

  it('reloads the page once, and not again a moment later', () => {
    const now = 1_000_000;

    expect(reloadForNewBuild(now)).toBe(true);
    expect(reloadForNewBuild(now + 5_000)).toBe(false);
    expect(reload).toHaveBeenCalledTimes(1);

    // A later deploy, long after: one reload again.
    expect(reloadForNewBuild(now + 10 * 60_000)).toBe(true);
    expect(reload).toHaveBeenCalledTimes(2);
  });
});
