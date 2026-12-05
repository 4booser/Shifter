import { describe, expect, it } from 'vitest';

import { FIRST_DAY_TILES, NARROW_TILES, TILE_IDS, tileOrder } from '@/components/dashboard/tile-set';

/**
 * The strip over the calendar when nobody has chosen its tiles.
 *
 * On a phone all twenty stood in ten rows between the tab and the calendar it
 * is named after, and on the first day fourteen of them were zeros.
 */
describe('the default tiles', () => {
  it('are all twenty on a wide screen once a day is worked, as they always were', () => {
    expect(tileOrder(null, false, true)).toEqual([...TILE_IDS]);
  });

  it('are four on a phone', () => {
    expect(tileOrder(null, true, true)).toEqual([...NARROW_TILES]);
    expect(NARROW_TILES.length).toBeLessThanOrEqual(4);
  });

  it('leave out the empty ones until a day is worked, at every width', () => {
    const wide = tileOrder(null, false, false);
    const narrow = tileOrder(null, true, false);

    for (const id of [...wide, ...narrow]) expect(FIRST_DAY_TILES).toContain(id);

    expect(wide).not.toContain('streak');
    expect(wide).not.toContain('tips');
    expect(narrow).toEqual(['today', 'pace', 'goal']);
  });

  it('never override a choice the person made, whatever the width or the data', () => {
    const chosen = ['tips', 'streak', 'best'];

    expect(tileOrder(chosen, true, false)).toEqual(chosen);
    expect(tileOrder(chosen, false, true)).toEqual(chosen);
    expect(tileOrder([], true, true)).toEqual([]);
  });

  it('drop a saved tile that no longer exists', () => {
    expect(tileOrder(['today', 'gone'], false, true)).toEqual(['today']);
  });

  it('give the picker the whole default for the width to switch from, even before a day is worked', () => {
    // The strip shows the short set; a switch flipped then saves from the
    // whole default, or the tiles still waiting for data would stay away for good.
    expect(tileOrder(null, true, false)).toEqual(['today', 'pace', 'goal']);
    expect([...tileOrder(null, true, true), 'tips']).toEqual(['today', 'pace', 'payday', 'goal', 'tips']);
  });
});
