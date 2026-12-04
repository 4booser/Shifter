/* One copy, read by the web and by the phone. */

/**
 * How this application writes a sum of money for somebody to read.
 *
 * The server's Figures.Money writes by the same rule, and the three run the
 * cases in money.cases.json beside this file: a figure the server put into a
 * sentence and the same figure the page drew beside it read alike.
 *
 * - The sum is rounded half away from zero to the decimals asked for, which
 *   is how the server rounds a kopeck (Kopecks.Round).
 * - A sum with kopecks shows all of them, «₴842,80» and never «₴842,8»; a
 *   whole sum shows none, «₴1 495» and not «₴1 495,00».
 * - Thousands are grouped with a no-break space in Russian and Ukrainian, so
 *   a figure never breaks across a line, and with a comma in English.
 * - The minus stands in front of everything, «−₴458», never «₴-458».
 *
 * No Intl: the phone formats on the animation thread too, where there is none,
 * and every function here is marked 'worklet' so it can run there. On the web
 * the mark is a plain string and does nothing.
 */

/** The way a person asked for money to be written. */
export interface MoneyStyle {
  /** The mark written beside the sum: '₴', 'zł', an ISO code, or '' for none. */
  mark: string;
  /** In front, «₴842,80», or behind, «842,80 zł». */
  before: boolean;
  /** Places after the comma a sum with kopecks shows: 2 is to the kopeck, 0 is whole. */
  decimals: number;
  /** Whether thousands are grouped. */
  group: boolean;
  /** 'ru', 'uk' or 'en': which comma and which space. */
  language: string;
}

/** What an account that never opened its settings sees: hryvnia, in front, to the kopeck. */
export const DEFAULT_STYLE: MoneyStyle = {
  mark: '₴',
  before: true,
  decimals: 2,
  group: true,
  language: 'ru',
};

const MINUS = '−';
const NO_BREAK = ' ';

/** The sum rounded to the places asked for, in whole units of the last place. Read off its shortest decimal form, so 1.005 is a kopeck up the way the server's decimal has it. */
const unitsOf = (value: number, decimals: number): number => {
  'worklet';

  const places = Math.max(0, Math.min(6, Math.trunc(decimals)));
  const shifted = Number(`${Math.abs(value)}e${places}`);

  return Number.isFinite(shifted) ? Math.round(shifted) : Math.round(Math.abs(value) * 10 ** places);
};

/** How many places a sum shows: all of them where it has kopecks, none where it is whole. */
export function fractionDigits(value: number, decimals: number): number {
  'worklet';

  const places = Math.max(0, Math.min(6, Math.trunc(decimals)));

  return places > 0 && unitsOf(value, places) % 10 ** places !== 0 ? places : 0;
}

const grouped = (digits: string, separator: string): string => {
  'worklet';

  let out = '';

  for (let index = 0; index < digits.length; index++) {
    if (index > 0 && (digits.length - index) % 3 === 0) out += separator;

    out += digits[index];
  }

  return out;
};

/** The figure alone, with no sign and no mark: «1 495», «842,80», «1,495.50» in English. */
export function amountText(value: number, style: Pick<MoneyStyle, 'decimals' | 'group' | 'language'>): string {
  'worklet';

  const places = Math.max(0, Math.min(6, Math.trunc(style.decimals)));
  const units = unitsOf(value, places);
  const shown = fractionDigits(value, places);
  const english = style.language === 'en';
  const whole = `${Math.floor(units / 10 ** places)}`;
  const head = style.group ? grouped(whole, english ? ',' : NO_BREAK) : whole;

  if (shown === 0) return head;

  const tail = `${units % 10 ** places}`.padStart(places, '0');

  return `${head}${english ? '.' : ','}${tail}`;
}

/** A sum with its sign and its mark: «₴842,80», «−₴458», «640 PLN». */
export function moneyText(value: number, style: MoneyStyle): string {
  'worklet';

  const text = amountText(value, style);
  // Nought is nought whichever side of it the sum was rounded from.
  const sign = value < 0 && unitsOf(value, style.decimals) !== 0 ? MINUS : '';

  if (style.mark === '') return `${sign}${text}`;

  return style.before ? `${sign}${style.mark}${text}` : `${sign}${text} ${style.mark}`;
}

/** The style for a sum in a currency of its own: the person's mark for their own currency, else the ISO code behind the figure. */
export function styleIn(code: string | null | undefined, style: MoneyStyle, base = 'UAH'): MoneyStyle {
  'worklet';

  if (code == null || code === '' || code === base) return style;

  return { ...style, mark: code, before: false };
}
