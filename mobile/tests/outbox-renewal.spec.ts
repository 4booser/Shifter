import { beforeEach, describe, expect, it, vi } from 'vitest';

/*
 * The queue and the real request layer together. A phone that was offline for
 * longer than an access token lives comes back with every held write answered
 * 401 first: the session has to be renewed and the writes sent, not dropped as
 * refused. And a phone that changed hands sends each held write under the
 * account that made it, never under the next one.
 */

/** The queue under its own key, everything else the store keeps under the rest. */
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
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));

/** An access token as the server writes it, as far as the phone reads one. */
const token = (account: number, which: string) =>
  `${which}.${btoa(JSON.stringify({ 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier': String(account) }))}.sig`;

const STALE = { access_token: token(1, 'stale'), refresh_token: 'live-refresh' };
const RENEWED = { access_token: token(1, 'renewed'), refresh_token: 'next-refresh' };
const SOMEBODY_ELSE = { access_token: token(2, 'theirs'), refresh_token: 'their-refresh' };

type Reply = { status: number; body?: unknown };

const server = {
  calls: [] as { url: string; method?: string; authorization: string | null }[],
  renewal: (() => ({ status: 200, body: RENEWED })) as () => Reply | Error,
  /** Who the server lets in. */
  valid: new Set<string>([RENEWED.access_token, SOMEBODY_ELSE.access_token]),
};

const day = (date: string) => ({ date, version: 2, shifts: [], sales: [], tips: 100, deductions: 0, note: null });

const held = (date: string, owner: string) => ({
  id: date,
  at: 1,
  method: 'PUT',
  path: `/shifter/v1/days/${date}`,
  body: { tips: 100, version: 1 },
  days: [date],
  label: date,
  owner,
});

beforeEach(() => {
  vi.resetModules();
  server.calls = [];
  server.renewal = () => ({ status: 200, body: RENEWED });
  disk.raw = JSON.stringify([held('2026-11-20', '1'), held('2026-11-21', '1'), held('2026-11-22', '1')]);
  disk.other.clear();

  vi.stubGlobal('fetch', async (input: unknown, init?: { method?: string; headers?: Record<string, string> }) => {
    const url = String(input);
    const authorization = init?.headers?.Authorization ?? null;

    server.calls.push({ url, method: init?.method, authorization });

    const reply = url.endsWith('/shifter/v1/auth/refresh')
      ? server.renewal()
      : authorization !== null && server.valid.has(authorization.slice('Bearer '.length))
        ? { status: 200, body: day(url.slice(-10)) }
        : { status: 401, body: { message: 'Unauthorized' } };

    if (reply instanceof Error) throw reply;

    return new Response(JSON.stringify(reply.body), { status: reply.status });
  });
});

async function phone(session: typeof STALE) {
  const api = await import('@/lib/api');
  const lost = vi.fn();

  api.onAuthLost(lost);
  await api.setSession(session);

  const { useOutbox } = await import('@/store/outbox');

  await useOutbox.getState().hydrate();

  return { ...api, useOutbox, lost };
}

const writes = () => server.calls.filter((call) => call.method === 'PUT');

describe('held writes after the access token ran out', () => {
  it('all go, through one renewal, and none is refused', async () => {
    const { useOutbox, getSession, lost } = await phone(STALE);

    const sent = await useOutbox.getState().flush();

    expect(sent).toBe(3);
    expect(useOutbox.getState().pending).toEqual([]);
    expect(useOutbox.getState().refused).toBe(0);
    expect(server.calls.filter((call) => call.url.endsWith('/auth/refresh'))).toHaveLength(1);
    expect(getSession()).toEqual(RENEWED);
    expect(lost).not.toHaveBeenCalled();
  });

  it.each([
    ['no answer at all', () => new TypeError('Network request failed')],
    ['a request to wait', () => ({ status: 429, body: {} })],
    ['a server not taking requests', () => ({ status: 503, body: {} })],
  ])('stay held when the renewal meets %s', async (_what, renewal) => {
    server.renewal = renewal;

    const { useOutbox, lost, getSession } = await phone(STALE);

    expect(await useOutbox.getState().flush()).toBe(0);
    expect(useOutbox.getState().pending).toHaveLength(3);
    expect(useOutbox.getState().refused).toBe(0);

    // None of them says the token was spent: the session stays, and so do the writes.
    expect(getSession()).toEqual(STALE);
    expect(lost).not.toHaveBeenCalled();
  });

  it('stay held for their owner when the session is over', async () => {
    server.renewal = () => ({ status: 401, body: {} });

    const { useOutbox, lost } = await phone(STALE);

    await useOutbox.getState().flush();

    expect(lost).toHaveBeenCalledTimes(1);
    expect(useOutbox.getState().refused).toBe(0);
    expect(JSON.parse(disk.raw!)).toHaveLength(3);
  });
});

describe('held writes on a phone that changed hands', () => {
  it('go only under the account that made them', async () => {
    const { useOutbox, setSession } = await phone(SOMEBODY_ELSE);

    // Not shown, not sent, not lost.
    expect(useOutbox.getState().pending).toEqual([]);
    expect(await useOutbox.getState().flush()).toBe(0);
    expect(writes()).toEqual([]);

    await setSession(RENEWED);
    await useOutbox.getState().regroup();

    expect(useOutbox.getState().pending).toHaveLength(3);
    expect(await useOutbox.getState().flush()).toBe(3);
    expect(writes().every((call) => call.authorization === `Bearer ${RENEWED.access_token}`)).toBe(true);
  });

  it('are kept under their owner when another account holds a write of its own', async () => {
    const { useOutbox } = await phone(SOMEBODY_ELSE);

    await useOutbox.getState().hold([{ method: 'PUT', path: '/shifter/v1/days/2026-11-25', body: {}, days: ['2026-11-25'], label: 'x' }]);

    const stored = JSON.parse(disk.raw!) as { owner: string }[];

    expect(stored.map((entry) => entry.owner).sort()).toEqual(['1', '1', '1', '2']);
  });
});
