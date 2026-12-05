/** Which tiles the strip over the calendar shows when nobody has chosen. */

export const TILE_IDS = [
  'today', 'pace', 'goal', 'payday', 'bank', 'streak', 'best', 'hours', 'tips', 'heat',
  'hourly', 'nights', 'overtime', 'planned', 'places', 'weekday', 'deductions', 'week',
  'guests', 'rest',
] as const;

export type TileId = (typeof TILE_IDS)[number];

/**
 * A phone's default: four tiles, two rows.
 *
 * All twenty in two columns were ten rows, some 1 300px of figures between a
 * person and the calendar the tab is named after; the month started almost
 * two screens down. Four keep the month's heading on the first screen and are
 * the four a glance on the way to work wants.
 */
export const NARROW_TILES: readonly TileId[] = ['today', 'pace', 'payday', 'goal'];

/**
 * The tiles that say something before a single day is worked.
 *
 * The rest are zeros and dashes on the first day — no streak, no best day, no
 * tips — and fourteen of them in a row told somebody who had just put their
 * shifts in that there was nothing here. They appear once a worked day gives
 * them something to say. The goal and the bank are invitations, not figures,
 * so they stay.
 */
export const FIRST_DAY_TILES: readonly TileId[] = ['today', 'pace', 'goal', 'bank', 'hours', 'planned'];

/** The phone's width as the tile grid's own `sm:` step sees it, so the default and the columns change at one point. */
export const NARROW_QUERY = '(max-width: 639px)';

/**
 * The strip's order: the person's own choice where there is one, at every
 * width and whatever the data; otherwise the default for this width, cut to
 * what has something to say until a day is worked. The tile picker is handed
 * this same order, so the first switch flipped on a phone saves the four plus
 * or minus one, not all twenty.
 */
export function tileOrder(saved: readonly string[] | null | undefined, narrow: boolean, worked: boolean): TileId[] {
  if (saved != null) return saved.filter((id): id is TileId => (TILE_IDS as readonly string[]).includes(id));

  const base = narrow ? NARROW_TILES : TILE_IDS;

  return worked ? [...base] : base.filter((id) => FIRST_DAY_TILES.includes(id));
}
