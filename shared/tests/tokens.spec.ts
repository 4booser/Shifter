import { fontSize, palette } from '../tokens/tokens';

/*
 * The shape of the shared tokens. Whether the clients draw with them is held
 * on each side: web/tests/tokens.spec.ts against globals.css, and
 * mobile/tests/tokens.spec.ts against what the phone cannot import.
 */

describe('the palette', () => {
  it('has the same tokens in both schemes', () => {
    expect(Object.keys(palette.dark).sort()).toEqual(Object.keys(palette.light).sort());
  });

  it.each(['light', 'dark'] as const)('is opaque hex in %s, but for the soft tint', (scheme) => {
    for (const [token, colour] of Object.entries(palette[scheme])) {
      if (token === 'accentSoft') expect(colour).toMatch(/^rgba\(\d+, \d+, \d+, 0\.\d+\)$/);
      else expect(colour, token).toMatch(/^#[0-9a-f]{6}$/);
    }
  });

  it.each(['light', 'dark'] as const)('tints the accent with the accent itself in %s', (scheme) => {
    const { accent, accentSoft } = palette[scheme];
    const rgb = [1, 3, 5].map((at) => parseInt(accent.slice(at, at + 2), 16)).join(', ');

    expect(accentSoft.startsWith(`rgba(${rgb}, `)).toBe(true);
  });
});

describe('the type scale', () => {
  const sizes = Object.values(fontSize);

  it('climbs, step after step', () => {
    expect(sizes).toEqual([...sizes].sort((a, b) => a - b));
    expect(new Set(sizes).size).toBe(sizes.length);
  });

  it('is twelve steps at the most', () => {
    expect(sizes.length).toBeLessThanOrEqual(12);
  });

  it('keeps one step under the eleven-point floor', () => {
    expect(sizes.filter((size) => size < 11)).toEqual([fontSize.micro]);
  });
});
