/* One copy, read by the web and by the phone. */

/**
 * The visual tokens both clients draw with: the base palette and the type
 * scale.
 *
 * The web is the reference. Its stylesheet (web/src/app/globals.css) holds
 * these values as CSS variables, where the contrast spec checks them against
 * the surfaces they are painted on, and web/tests/tokens.spec.ts holds the
 * stylesheet to this file. The phone imports the palette and the scale from
 * here directly. The web's named themes (sand, ocean, plum and the rest) are a
 * layer over these two blocks and stay in the stylesheet only.
 *
 * Data only: this file is bundled into both clients and imports nothing.
 */

/** The colours every screen is built from. Hex is opaque; a soft tint carries its own alpha. */
export interface BasePalette {
  /** The page ground. */
  bg: string;
  /** A card on the ground. */
  surface: string;
  /** A well or a chosen row inside a card. */
  surface2: string;
  border: string;
  borderStrong: string;
  text: string;
  /** Secondary text: a hint, a caption. Still text somebody has to read. */
  muted: string;
  /**
   * The quietest text, a footnote or an axis label: quieter than muted, still
   * text and not decoration.
   */
  faint: string;
  /** The default accent. The web lets a person pick their own over it. */
  accent: string;
  /** Text and icons drawn on a solid accent. */
  accentInk: string;
  /** The accent as a tint under something. */
  accentSoft: string;
  good: string;
  danger: string;
  warn: string;
}

export const palette: Record<'light' | 'dark', BasePalette> = {
  light: {
    bg: '#f4f2ed',
    surface: '#fdfcfa',
    surface2: '#f1efe9',
    border: '#e2ded4',
    borderStrong: '#c9c4b6',
    text: '#1c1b18',
    muted: '#605d55',
    // Lighter than muted, and still 4.5 to 1 on the darkest ground of every
    // light theme, sand's page and its inset panels, where hints sit most.
    faint: '#6d695d',
    accent: '#4f46e5',
    accentInk: '#ffffff',
    accentSoft: 'rgba(79, 70, 229, 0.12)',
    good: '#1b7f4d',
    danger: '#c73e4e',
    warn: '#a16207',
  },
  dark: {
    bg: '#17181c',
    surface: '#1f2126',
    surface2: '#26282e',
    border: '#30333b',
    borderStrong: '#454955',
    text: '#eceef2',
    muted: '#9aa0ac',
    faint: '#888e99',
    // The light indigo reads at 2.6 to 1 on the dark card; this one clears
    // the floor, and near-black reads on it where white would not.
    accent: '#8b8ef7',
    accentInk: '#111319',
    accentSoft: 'rgba(139, 142, 247, 0.14)',
    good: '#52c98a',
    danger: '#f07884',
    warn: '#e0a63c',
  },
};

/**
 * The type scale, in CSS pixels at the web's default 15px root, which are
 * also the phone's points.
 *
 * The web sets each step in rem (the value here over 15), so a person's font
 * size setting still moves every step together. The phone sets the number as
 * it is. Twelve steps cover both clients: what used to be forty-five sizes on
 * the web and thirty-odd on the phone landed on the nearest step.
 *
 * `micro` is below the eleven points the phone otherwise keeps to. It is for
 * places with a hard width and a glance's worth of reading: a tab label, the
 * figure inside a calendar cell, a month name on a chart axis.
 *
 * `display` is the single figure a screen is built around, and the shared
 * story picture draws its figure at twice that.
 */
export const fontSize = {
  micro: 10,
  '2xs': 11,
  xs: 12,
  sm: 13,
  md: 14,
  base: 15,
  lg: 16,
  xl: 18,
  '2xl': 20,
  '3xl': 24,
  '4xl': 30,
  display: 48,
} as const;

export type FontStep = keyof typeof fontSize;

/** The web's root size the scale is written against. */
export const ROOT_PX = 15;
