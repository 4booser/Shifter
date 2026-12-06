import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * A request nobody answers. The phone's own fetch waits for ever on Android,
 * and the queue runs one pass at a time: one write that never came back held
 * every later pass, every save of a day in the queue and the closing of a live
 * shift until the app was restarted. Now a request gives up after a while,
 * and what gave up is a write held for later, not a write refused.
 */

const disk = vi.hoisted(() => ({ raw: null as string | null, other: new Map<string, string>() }));

vi.mock('@react-native-async-storage/async-storage', () => ({
  default: {
    getItem: async (key: string) => (key === 'shifter.outbox' ? disk.raw : (disk.other.get(key) ?? null)),
    setItem: async (key: string, value: string) => {
      if (key === 'shifter.outbox') disk.raw = value;
      else disk.other.set(key, value);
    },
    removeItem: async () => undefined,
  },
}));
vi.mock('expo-constants', () => ({ default: { expoConfig: { extra: {} } } }));
vi.mock('react-native', () => ({ Platform: { OS: 'android' } }));

const ACCOUNT = `x.${btoa(JSON.stringify({ 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier': '1' }))}.y`;
const DATE = '2026-11-20';

const network = {
  /** False: every request hangs until its signal ends it, as a half-open connection does. */
  up: false,
  calls: [] as string[],
};

const answered = (url: string) =>
  new Response(
    JSON.stringify({ date: url.slice(-10), version: 2, shifts: [], sales: [], tips: 100, deductions: 0, note: null }),
    { status: 200 },
  );

beforeEach(() => {
  vi.useFakeTimers();
  vi.resetModules();
  network.up = false;
  network.calls = [];
  disk.other.clear();
  disk.raw = JSON.stringify([
    {
      id: 'held',
      at: 1,
      method: 'PUT',
      path: `/shifter/v1/days/${DATE}`,
      body: { tips: 100, version: 1 },
      days: [DATE],
      label: DATE,
      owner: '1',
    },
  ]);

  vi.stubGlobal('fetch', (input: unknown, init?: { signal?: AbortSignal }) => {
    const url = String(input);

    network.calls.push(url);

    if (network.up) return Promise.resolve(answered(url));

    return new Promise((_, reject) => {
      init?.signal?.addEventListener('abort', () => reject(new DOMException('The operation was aborted.', 'AbortError')));
    });
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

async function phone() {
  const api = await import('@/lib/api');

  await api.setSession({ access_token: ACCOUNT, refresh_token: 'r' });

  const { putDay, useOutbox } = await import('@/store/outbox');
  const { failureOf } = await import('@/lib/outbox');

  await useOutbox.getState().hydrate();

  return { ...api, putDay, useOutbox, failureOf };
}

describe('a request nobody answers', () => {
  it('gives up after a while, in the reader’s language, as a write to hold rather than one refused', async () => {
    const { api, failureOf, NoAnswer, ANSWER_WAIT_MS } = await phone();
    const asked = api('/shifter/v1/shifts').catch((caught: unknown) => caught);

    await vi.advanceTimersByTimeAsync(ANSWER_WAIT_MS);

    const caught = await asked;

    expect(caught).toBeInstanceOf(NoAnswer);
    expect((caught as Error).message).toBe('Нет связи с сервером.');
    expect((caught as { status?: number }).status).toBeUndefined();
    expect(failureOf(caught)).toBe('offline');
  });

  it('ends the queue’s pass with the write still held, and the next pass is a new one', async () => {
    const { useOutbox, ANSWER_WAIT_MS } = await phone();
    const first = useOutbox.getState().flush();

    await vi.advanceTimersByTimeAsync(ANSWER_WAIT_MS);

    expect(await first).toBe(0);
    expect(useOutbox.getState().pending).toHaveLength(1);
    expect(useOutbox.getState().refused).toBe(0);

    network.up = true;

    expect(await useOutbox.getState().flush()).toBe(1);
    expect(useOutbox.getState().pending).toHaveLength(0);
    expect(network.calls.filter((url) => url.endsWith(DATE))).toHaveLength(2);
  });

  it('ends a save of a day the queue holds with an error instead of leaving it waiting', async () => {
    const { putDay, useOutbox, NoAnswer, ANSWER_WAIT_MS } = await phone();
    const saved = putDay(DATE, { tips: 200, version: 1 } as never).catch((caught: unknown) => caught);

    // The held write first, then the save itself.
    await vi.advanceTimersByTimeAsync(ANSWER_WAIT_MS * 2);

    expect(await saved).toBeInstanceOf(NoAnswer);
    expect(useOutbox.getState().pending).toHaveLength(1);
  });

  it('ends the closing of a live shift for a day the queue holds', async () => {
    const { useOutbox, NoAnswer, ANSWER_WAIT_MS } = await phone();
    const { writeFinishedShift } = await import('@/lib/live-finish');
    const closed = writeFinishedShift({
      live: {
        date: DATE,
        shiftId: 4,
        name: 'Вечер',
        symbol: null,
        startedAt: new Date(`${DATE}T11:00:00`).toISOString(),
        hourlyRate: null,
        plannedStart: '11:00',
        plannedEnd: '22:00',
      },
      endAt: new Date(`${DATE}T22:00:00`).toISOString(),
    }).catch((caught: unknown) => caught);

    await vi.advanceTimersByTimeAsync(ANSWER_WAIT_MS * 3);

    expect(await closed).toBeInstanceOf(NoAnswer);
    expect(useOutbox.getState().pending).toHaveLength(1);
  });
});
