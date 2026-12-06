import { afterEach, describe, expect, it, vi } from 'vitest';

import { addressFault, ClientPolicy, clientTag, compareVersions, updateVerdict } from '@/lib/client-version';

/*
 * Which build this is, as the server hears it, and what the server's answer
 * means for it. The gate shuts the whole app, so it shuts only on a clear
 * answer: a version it cannot read, or no policy at all, leaves it open.
 */

vi.mock('react-native', () => ({ Platform: { OS: 'ios' } }));

describe('the name a build goes by', () => {
  it('is the store version, the build number and the platform', () => {
    expect(clientTag('1.2.0', '14', 'ios')).toBe('mobile/1.2.0+14 (ios)');
    expect(clientTag('1.0.0', '3', 'android')).toBe('mobile/1.0.0+3 (android)');
  });
});

describe('two versions', () => {
  it.each([
    ['1.0.0', '1.0.0', 0],
    ['1.0', '1.0.0', 0],
    ['1.0.1', '1.0.0', 1],
    ['1.9.0', '1.10.0', -1],
    ['2', '1.99.99', 1],
    ['0.9.9', '1.0.0', -1],
  ])('%s against %s is %d', (a, b, expected) => {
    expect(compareVersions(a, b)).toBe(expected);
  });

  it.each([
    [null, '1.0.0'],
    ['1.0.0', null],
    ['v1.0.0', '1.0.0'],
    ['1.0.0-beta', '1.0.0'],
    ['', '1.0.0'],
  ])('%j against %j is no comparison at all', (a, b) => {
    expect(compareVersions(a, b)).toBeNull();
  });
});

describe('what the policy means for a build', () => {
  const policy = (ios: Partial<ClientPolicy['ios']>, android: Partial<ClientPolicy['android']> = {}): ClientPolicy => ({
    ios: { min_supported: null, latest: null, store_url: null, ...ios },
    android: { min_supported: null, latest: null, store_url: null, ...android },
  });

  it('shuts the app below the minimum', () => {
    expect(updateVerdict(policy({ min_supported: '1.2.0' }), 'ios', '1.1.9')).toBe('required');
  });

  it('lets the minimum itself in', () => {
    expect(updateVerdict(policy({ min_supported: '1.2.0' }), 'ios', '1.2.0')).toBe('current');
  });

  it('mentions a newer one without shutting anything', () => {
    expect(updateVerdict(policy({ min_supported: '1.0.0', latest: '1.3.0' }), 'ios', '1.2.0')).toBe('available');
  });

  it('reads its own platform’s line and not the other one', () => {
    const android = policy({}, { min_supported: '9.0.0' });

    expect(updateVerdict(android, 'ios', '1.0.0')).toBe('current');
    expect(updateVerdict(android, 'android', '1.0.0')).toBe('required');
  });

  it.each([
    ['no policy', null, 'ios'],
    ['a platform with no line', policy({ min_supported: '9.0.0' }), 'web'],
    ['a minimum that is not a version', policy({ min_supported: 'soon' }), 'ios'],
  ] as const)('is current on %s', (_, given, os) => {
    expect(updateVerdict(given, os, '1.0.0')).toBe('current');
  });
});

describe('the server a release build may talk to', () => {
  it('is the production site', () => {
    expect(addressFault('https://shifter.ink', false)).toBeNull();
    expect(addressFault('https://www.shifter.ink/', false)).toBeNull();
  });

  it.each([
    ['http://shifter.ink', 'not https'],
    ['http://localhost:5208', 'not https'],
    ['https://localhost:5208', 'not public'],
    ['https://192.168.1.20:5208', 'not public'],
    ['https://10.0.0.5', 'not public'],
    ['https://172.20.1.1', 'not public'],
    ['https://laptop.local', 'not public'],
    ['shifter.ink', 'not an address'],
  ])('is not %s (%s)', (base, fault) => {
    expect(addressFault(base, false)).toBe(fault);
  });

  it('is anything at all for a development build', () => {
    expect(addressFault('http://192.168.1.20:5208', true)).toBeNull();
  });
});

describe('every request the app makes', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.unstubAllEnvs();
    vi.resetModules();
  });

  it('says which build it came from, and goes to the production site when nothing else is set', async () => {
    // As in a build made without the variable; app.json's extra is empty here.
    vi.stubEnv('EXPO_PUBLIC_API_BASE', '');

    const sent: { url: string; headers: Record<string, string> }[] = [];

    vi.stubGlobal('fetch', async (url: string, init: { headers: Record<string, string> }) => {
      sent.push({ url, headers: init.headers });

      return new Response(JSON.stringify({ ok: true }), { status: 200 });
    });

    const { api, upload } = await import('@/lib/api');

    await api('/shifter/v1/days');
    await api('/shifter/v1/push/device', { body: { token: 'x' } });
    await upload('/shifter/v1/import/photo', new FormData());

    expect(sent.map((request) => request.url)).toEqual([
      'https://shifter.ink/shifter/v1/days',
      'https://shifter.ink/shifter/v1/push/device',
      'https://shifter.ink/shifter/v1/import/photo',
    ]);

    for (const request of sent) expect(request.headers['X-Shifter-Client']).toBe('mobile/1.0.0+1 (ios)');

    // And the headers it already had stay.
    expect(sent[1].headers['Content-Type']).toBe('application/json');
  });

  it('is never sent from a release build that points at a laptop, and the app says why', async () => {
    vi.stubEnv('EXPO_PUBLIC_API_BASE', 'http://192.168.1.20:5208');

    const fetch = vi.fn();

    vi.stubGlobal('fetch', fetch);

    const { api, ADDRESS_FAULT, NoAnswer } = await import('@/lib/api');

    expect(ADDRESS_FAULT).toBe('not https');
    await expect(api('/shifter/v1/days')).rejects.toBeInstanceOf(NoAnswer);
    expect(fetch).not.toHaveBeenCalled();
  });
});
