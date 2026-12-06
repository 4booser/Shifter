import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { AUTH_PATHS } from '@/lib/auth-session';

/*
 * A renewal of the session and the person changing under it. A request that
 * went out under one session and comes back after its person signed out, or
 * somebody else signed in, belongs to nobody here any more: it neither ends
 * nor replaces the session the phone has now, and it never goes again under
 * the other person's token. And a renewal that gets no answer offers the
 * token again soon enough for the server to forgive the second offer.
 */

vi.mock('@react-native-async-storage/async-storage', () => ({
  default: { getItem: async () => null, setItem: async () => undefined, removeItem: async () => undefined },
}));
vi.mock('expo-secure-store', () => ({
  getItemAsync: async () => null,
  setItemAsync: async () => undefined,
  deleteItemAsync: async () => undefined,
}));
vi.mock('expo-constants', () => ({ default: { expoConfig: { extra: {} } } }));
vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));

const account = (id: number, which: string) =>
  `${which}.${btoa(JSON.stringify({ 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier': String(id) }))}.sig`;

const A = { access_token: account(1, 'a'), refresh_token: 'refresh-a' };
const A2 = { access_token: account(1, 'a2'), refresh_token: 'refresh-a2' };
const B = { access_token: account(2, 'b'), refresh_token: 'refresh-b' };

type Sent = { url: string; body: unknown; bearer: string | null; at: number };

/** Requests as they left, each answered when the test says so. */
const wire = {
  sent: [] as Sent[],
  answers: [] as ((response: Response | Error) => void)[],
};

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status });

beforeEach(() => {
  vi.resetModules();
  wire.sent = [];
  wire.answers = [];

  vi.stubGlobal('fetch', (input: unknown, init?: { body?: string; headers?: Record<string, string>; signal?: AbortSignal }) => {
    wire.sent.push({
      url: String(input).replace('http://localhost:5208', ''),
      body: init?.body === undefined ? undefined : JSON.parse(init.body),
      bearer: init?.headers?.Authorization?.slice('Bearer '.length) ?? null,
      at: Date.now(),
    });

    return new Promise<Response>((resolve, reject) => {
      wire.answers.push((answer) => (answer instanceof Error ? reject(answer) : resolve(answer)));
      init?.signal?.addEventListener('abort', () => reject(new DOMException('The operation was aborted.', 'AbortError')));
    });
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

/** Lets the requests under way reach the wire. */
const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

async function phone() {
  const api = await import('@/lib/api');
  const lost = vi.fn();

  api.onAuthLost(lost);
  await api.setSession(A);

  return { ...api, lost };
}

describe('a renewal that comes back after the person changed', () => {
  async function renewingWhenBSignsIn() {
    const tools = await phone();
    const asked = tools.api('/shifter/v1/shifts').catch((caught: unknown) => caught);

    await settle();
    wire.answers[0](json(401, {}));
    await settle();

    // The renewal is out; A signs out and B signs in meanwhile.
    expect(wire.sent[1].url).toBe(AUTH_PATHS.refresh);
    await tools.setSession(null);
    await tools.setSession(B);

    return { ...tools, asked };
  }

  it('with a new pair, leaves B signed in and asks the server to end the pair nobody holds', async () => {
    const { asked, getSession, lost } = await renewingWhenBSignsIn();

    wire.answers[1](json(200, A2));

    expect(await asked).toMatchObject({ status: 401 });
    expect(getSession()).toEqual(B);
    expect(lost).not.toHaveBeenCalled();

    await settle();

    const ended = wire.sent.find((sent) => sent.url === AUTH_PATHS.logout);

    expect(ended?.body).toEqual({ refresh_token: A2.refresh_token });
    expect(wire.sent.some((sent) => sent.url === '/shifter/v1/shifts' && sent.bearer === B.access_token)).toBe(false);
  });

  it('refused, does not sign B out', async () => {
    const { asked, getSession, lost } = await renewingWhenBSignsIn();

    wire.answers[1](json(401, {}));

    expect(await asked).toMatchObject({ status: 401 });
    expect(getSession()).toEqual(B);
    expect(lost).not.toHaveBeenCalled();
  });
});

describe('a request of one person that comes back refused after another signed in', () => {
  it('is not sent again under the other person’s token', async () => {
    const { api, setSession, getSession, lost } = await phone();
    const asked = api('/shifter/v1/days/2026-11-20', { method: 'PUT', body: { tips: 1 } }).catch((caught: unknown) => caught);

    await settle();
    await setSession(null);
    await setSession(B);
    wire.answers[0](json(401, {}));

    expect(await asked).toMatchObject({ status: 401 });
    expect(wire.sent.map((sent) => sent.url)).toEqual(['/shifter/v1/days/2026-11-20']);
    expect(getSession()).toEqual(B);
    expect(lost).not.toHaveBeenCalled();
  });
});

describe('a renewal nobody answers', () => {
  it('offers the token again within the seconds the server forgives a second offer', async () => {
    vi.useFakeTimers();

    const { api, RENEW_WAIT_MS, ANSWER_WAIT_MS } = await phone();
    const asked = api('/shifter/v1/shifts').catch((caught: unknown) => caught);

    await vi.advanceTimersByTimeAsync(0);
    wire.answers[0](json(401, {}));
    await vi.advanceTimersByTimeAsync(RENEW_WAIT_MS + ANSWER_WAIT_MS);

    const offers = wire.sent.filter((sent) => sent.url === AUTH_PATHS.refresh);

    expect(offers).toHaveLength(2);
    expect(offers[1].at - offers[0].at).toBeLessThan(10_000);
    // Still nothing: the session waits for the network rather than ending.
    expect(await asked).toMatchObject({ message: 'Нет связи с сервером.' });
  });
});
