/*
 * The accent a person picked, made to hold on the ground it is painted on.
 *
 * The themes set their own accent in globals.css: the indigo on light grounds
 * and a lighter one on dark grounds, because the indigo there is 2.6 to 1
 * against the surface and a focus ring drawn in it cannot be seen. Writing the
 * picked colour inline on <html> beats every theme block, so it is written only
 * when somebody picked something other than the default, and first it is moved
 * until it clears 3 to 1 against both the surface and the page (WCAG 1.4.11,
 * the floor for a focus ring and a «today» outline): lighter on a dark ground,
 * darker on a light one, where the pale presets were under 2 to 1.
 */

/** The accent the themes already carry; picking it means «the theme's own». */
export const DEFAULT_ACCENT = '#4F46E5';

/** What an accent needs against the ground it sits on. */
export const ACCENT_FLOOR = 3;

const HEX = /^#[0-9a-f]{6}$/i;

export const isHex = (value: string): boolean => HEX.test(value.trim());

function parse(hex: string): [number, number, number] {
  const value = hex.trim().replace('#', '');

  return [0, 2, 4].map((at) => parseInt(value.slice(at, at + 2), 16)) as [number, number, number];
}

const toHex = (channels: number[]): string =>
  `#${channels.map((c) => Math.round(c).toString(16).padStart(2, '0')).join('')}`;

const linear = (channel: number): number => {
  const c = channel / 255;

  return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
};

export function luminance(hex: string): number {
  const [r, g, b] = parse(hex).map(linear);

  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

/** The WCAG ratio, 1 (identical) to 21 (black on white). */
export function contrast(one: string, two: string): number {
  const [light, dark] = [luminance(one), luminance(two)].sort((a, b) => b - a);

  return (light + 0.05) / (dark + 0.05);
}

/** The colour moved towards white by a share of the way. */
export function lighten(hex: string, amount: number): string {
  return toHex(parse(hex).map((channel) => channel + (255 - channel) * amount));
}

/** The colour moved towards black by a share of the way. */
export function darken(hex: string, amount: number): string {
  return toHex(parse(hex).map((channel) => channel * (1 - amount)));
}

export function hexToRgba(hex: string, alpha: number): string {
  const [r, g, b] = parse(hex);

  return `rgb(${r} ${g} ${b} / ${alpha * 100}%)`;
}

/** Button ink on the accent: white wherever white reads (4.5 to 1), and otherwise whichever of white and near-black reads better. */
export function readable(hex: string): string {
  const white = contrast(hex, '#ffffff');

  return white >= 4.5 || white >= contrast(hex, '#111319') ? '#ffffff' : '#111319';
}

/**
 * The accent moved just far enough to clear the floor against every ground
 * given — away from the grounds, so lighter on dark ones and darker on light
 * ones — and unchanged when it already does.
 */
export function fitAccent(accent: string, grounds: string[]): string {
  const holds = (colour: string) => grounds.every((ground) => contrast(colour, ground) >= ACCENT_FLOOR);

  if (grounds.length === 0 || holds(accent)) return accent;

  const dark = grounds.reduce((sum, ground) => sum + luminance(ground), 0) / grounds.length < 0.18;
  const move = dark ? lighten : darken;

  for (let step = 1; step <= 20; step++) {
    const colour = move(accent, step / 20);

    if (holds(colour)) return colour;
  }

  return dark ? '#ffffff' : '#000000';
}

/** The tokens the accent drives, as they are written onto the root. */
export function accentTokens(accent: string): Record<string, string> {
  return {
    '--accent': accent,
    '--accent-hover': lighten(accent, 0.14),
    '--accent-ink': readable(accent),
    '--ring': hexToRgba(accent, 0.2),
    '--accent-soft': hexToRgba(accent, 0.12),
  };
}

export const ACCENT_TOKENS = ['--accent', '--accent-hover', '--accent-ink', '--ring', '--accent-soft'];
