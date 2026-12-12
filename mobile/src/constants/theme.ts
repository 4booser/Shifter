import { fontSize, palette as base, type BasePalette } from '@/lib/tokens';

/**
 * Shifter's own palette: the web client's base colours, read from the one
 * copy in shared/tokens, under the names the screens here already use.
 *
 * Nothing here imports React Native, so the specs can read this file as the
 * screens do.
 */
export interface Palette {
  text: string;
  textSecondary: string;
  background: string;
  backgroundElement: string;
  backgroundSelected: string;
  border: string;
  accent: string;
  /**
   * Text and icons on a solid fill of this palette: the accent, and the
   * danger, good and muted fills beside it. White in the light scheme;
   * near-black in the dark one, where white on the lighter accent and red
   * reads under 3 to 1.
   */
  accentInk: string;
  accentSoft: string;
  good: string;
  danger: string;
}

const named = (tokens: BasePalette): Palette => ({
  text: tokens.text,
  textSecondary: tokens.muted,
  background: tokens.bg,
  backgroundElement: tokens.surface,
  backgroundSelected: tokens.surface2,
  border: tokens.border,
  accent: tokens.accent,
  accentInk: tokens.accentInk,
  accentSoft: tokens.accentSoft,
  good: tokens.good,
  danger: tokens.danger,
});

export const Colors: Record<'light' | 'dark', Palette> = {
  light: named(base.light),
  dark: named(base.dark),
};

export type ThemeColor = keyof Palette;

/**
 * The type scale, the same steps the web sets in rem. A size between two
 * steps is a third size nobody chose; a tests/type-scale spec counts them.
 */
export const FontSize = fontSize;
