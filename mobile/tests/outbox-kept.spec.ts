import { beforeEach, describe, expect, it, vi } from 'vitest';

import { madeOnce } from '@/lib/outbox';

/*
 * What the queue keeps. A write the server turned down for good is not
 * dropped in silence: it is kept with its days, across a restart, until
 * somebody has looked, sent it again or let it go. And a write that makes an
 * event goes under one name on every try, so the server that took it the
 * first time, whose answer never came back, does not make a second.
 */

const disk = vi.hoisted(() => new Map<string, string>());

vi.mock('@react-native-async-storage/async-storage', () => ({
  default: {
    getItem: async (key: string) => disk.get(key) ?? null,
    setItem: async (key: string, value: string) => void disk.set(key, value),
    removeItem: async (key: string) => void disk.delete(key),
  },
}));
vi.mock('expo-constants', () => ({ default: { expoConfig: { extra: {} } } }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));

const ACCESS = `x.${btoa(JSON.stringify({ 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier': '1' }))}.y`;

const server = {
  /** Dates the server turns down whatever is sent. */
  refuses: new Set<string>(),
  /** The events it holds, by the name the client gave them. */
  events: new Map<string, number>(),
  /** Takes the next event and loses its answer on the way back. */
  loseNextAnswer: false,
  writes: [] as string[],
};

beforeEach(() => {
  vi.resetModules();
  disk.clear();
  server.refuses = new Set();
  server.events = new Map();
  server.loseNextAnswer = false;
  server.writes = [];

  vi.stubGlobal('fetch', async (input: unknown, init?: { method?: string; body?: string }) => {
    const url = String(input);
    const body = init?.body === undefined ? {} : (JSON.parse(init.body) as { client_id?: string });

    server.writes.push(`${init?.method} ${url.replace('http://localhost:5208', '')}`);

    if (url.endsWith('/shifter/v1/events')) {
      const name = body.client_id ?? `nameless-${server.events.size}`;

      if (!server.events.has(name)) server.events.set(name, server.events.size + 1);

      if (server.loseNextAnswer) {
        server.loseNextAnswer = false;
        throw new TypeError('Network request failed');
      }

      return new Response(JSON.stringify({ id: server.events.get(name) }), { status: 200 });
    }

    // Whatever is removed is already gone, as after a first try whose answer was lost.
    if (init?.method === 'DELETE') return new Response(JSON.stringify({ message: 'Not found.' }), { status: 404 });

    const date = url.slice(-10);

    if (server.refuses.has(date)) {
      return new Response(JSON.stringify({ message: 'Some shifts do not exist.' }), { status: 404 });
    }

    return new Response(
      JSON.stringify({ date, version: 2, shifts: [], sales: [], tips: 100, deductions: 0, note: null }),
      { status: 200 },
    );
  });
});

/** The phone, signed in, as after a start: a new process each time it is called. */
async function phone() {
  vi.resetModules();

  const api = await import('@/lib/api');

  await api.setSession({ access_token: ACCESS, refresh_token: 'r' });

  const { useOutbox } = await import('@/store/outbox');

  await useOutbox.getState().hydrate();

  return useOutbox;
}

const day = (date: string) => ({
  method: 'PUT' as const,
  path: `/shifter/v1/days/${date}`,
  body: { tips: 100, version: 1 },
  days: [date],
  label: date,
});

describe('a write the server turned down for good', () => {
  it('is kept with its days, and is still there after a restart', async () => {
    const outbox = await phone();

    server.refuses.add('2026-11-21');
    await outbox.getState().hold([day('2026-11-20'), day('2026-11-21'), day('2026-11-22')]);

    expect(await outbox.getState().flush()).toBe(2);
    expect(outbox.getState().pending).toEqual([]);
    expect(outbox.getState().refused).toBe(1);
    expect(outbox.getState().turnedDown.map((entry) => entry.days)).toEqual([['2026-11-21']]);

    const again = await phone();

    expect(again.getState().refused).toBe(1);
    expect(again.getState().turnedDown[0].days).toEqual(['2026-11-21']);
    expect(again.getState().pending).toEqual([]);
  });

  it('goes again when asked, and stays kept if it is turned down again', async () => {
    const outbox = await phone();

    server.refuses.add('2026-11-21');
    await outbox.getState().hold([day('2026-11-21')]);
    await outbox.getState().flush();

    expect(await outbox.getState().retryRefused()).toBe(0);
    expect(outbox.getState().turnedDown).toHaveLength(1);

    server.refuses.clear();

    expect(await outbox.getState().retryRefused()).toBe(1);
    expect(outbox.getState().turnedDown).toEqual([]);
    expect(server.writes.filter((write) => write.endsWith('2026-11-21'))).toHaveLength(3);
  });

  it('is let go when somebody has looked, on the disk as well', async () => {
    const outbox = await phone();

    server.refuses.add('2026-11-21');
    await outbox.getState().hold([day('2026-11-21')]);
    await outbox.getState().flush();
    await outbox.getState().clearRefused();

    expect((await phone()).getState().refused).toBe(0);
  });

  it('turned down where nobody was watching is kept with its day too', async () => {
    const outbox = await phone();

    await outbox.getState().noteRefused(day('2026-11-23'));

    expect((await phone()).getState().turnedDown.map((entry) => entry.days)).toEqual([['2026-11-23']]);
  });
});

describe('a removal held for the network', () => {
  it('that finds the thing already gone, has done what it was for', async () => {
    const outbox = await phone();

    await outbox.getState().hold([
      { method: 'DELETE', path: '/shifter/v1/events/5', body: null, days: ['2026-11-24'], label: 'Стоматолог' },
    ]);

    expect(await outbox.getState().flush()).toBe(1);
    expect(outbox.getState().pending).toEqual([]);
    expect(outbox.getState().refused).toBe(0);
  });
});

describe('an event held for the network', () => {
  it('sent again after the first answer was lost, is made once', async () => {
    const outbox = await phone();

    server.loseNextAnswer = true;
    await outbox.getState().hold([
      {
        method: 'POST',
        path: '/shifter/v1/events',
        body: madeOnce({ name: 'Стоматолог', start_date: '2026-11-24', end_date: '2026-11-24' }, () => 'one-name'),
        days: ['2026-11-24'],
        label: 'Стоматолог',
      },
    ]);

    // The server made it, and the phone never heard: the write stays held.
    expect(await outbox.getState().flush()).toBe(0);
    expect(outbox.getState().pending).toHaveLength(1);

    expect(await outbox.getState().flush()).toBe(1);
    expect(server.writes.filter((write) => write.endsWith('/events'))).toHaveLength(2);
    expect(server.events.size).toBe(1);
  });

  it('gets a name of its own for each event made', () => {
    let count = 0;
    const name = () => `name-${(count += 1)}`;
    const one = madeOnce({ name: 'Отпуск' }, name);
    const two = madeOnce({ name: 'Отпуск' }, name);

    expect(one.client_id).not.toBe(two.client_id);
    expect(one).toEqual({ name: 'Отпуск', client_id: 'name-1' });
  });
});
