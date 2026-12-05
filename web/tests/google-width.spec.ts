import { describe, expect, it } from 'vitest';

import { googleWidth } from '@/components/auth/google-button';

/**
 * The width the Google button is drawn at: the card's own, inside the range
 * Google accepts. Drawn into a hidden host it measured 0, fell back to 320px
 * and pushed the sign-in card past the edge of a phone.
 */
describe('the Google button width', () => {
  it('is the room it is given', () => {
    expect(googleWidth(306)).toBe(306);
    expect(googleWidth(266.6)).toBe(266);
  });

  it('stays inside what Google accepts', () => {
    expect(googleWidth(0)).toBe(200);
    expect(googleWidth(900)).toBe(400);
  });
});
