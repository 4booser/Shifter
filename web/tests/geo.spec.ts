import { distanceMetres } from '@/lib/calendar/geo';

describe('distanceMetres', () => {
  it('is zero from a point to itself', () => {
    expect(distanceMetres(50.45, 30.52, 50.45, 30.52)).toBe(0);
  });

  it('measures a known city pair within a percent', () => {
    // Kyiv centre to Boryspil airport, ~29 km as the crow flies.
    const d = distanceMetres(50.4501, 30.5234, 50.345, 30.8947);

    expect(d).toBeGreaterThan(28_000);
    expect(d).toBeLessThan(30_500);
  });

  it('resolves a street-scale difference', () => {
    // ~111 metres per 0.001° of latitude.
    const d = distanceMetres(50.45, 30.52, 50.451, 30.52);

    expect(d).toBeGreaterThan(100);
    expect(d).toBeLessThan(125);
  });
});

describe('noPositionReason', () => {
  it('names each way the browser can fail to give a position, in words both dictionaries carry', async () => {
    const { noPositionReason } = await import('@/lib/calendar/geo');
    const { default: RU } = await import('@/lib/i18n/dictionaries.ru');
    const { default: UK } = await import('@/lib/i18n/dictionaries.uk');

    const reasons = [{ code: 1 }, { code: 2 }, { code: 3 }, null].map(noPositionReason);

    // A refusal, a device that cannot tell, a timeout and no geolocation at all are four different things to do.
    expect(new Set(reasons).size).toBe(4);
    expect(noPositionReason({ code: 1 })).toMatch(/Allow location access/);
    expect(noPositionReason({ code: 3 })).toMatch(/took too long/);

    for (const reason of reasons) {
      expect((RU as Record<string, string>)[reason], reason).toBeTruthy();
      expect((UK as Record<string, string>)[reason], reason).toBeTruthy();
    }
  });
});
