import { describe, expect, it, vi } from 'vitest';

import { DEFAULT_SETTINGS, type Settings } from '@/lib/settings/settings';

// The hook reads the stored settings; here it reads whatever the test put in
// this one variable, so the hook's own wiring is checked without React.
let held: Settings = DEFAULT_SETTINGS;

vi.mock('@/lib/settings/store', () => ({
  useSettings: (select: (state: { settings: Settings }) => unknown) => select({ settings: held }),
}));

const { foreignCode, formatMoney, formatMoneyIn, formatMoneyCompact, useMoney } = await import('@/lib/settings/money');

const settings = (patch: Partial<Settings> = {}): Settings => ({
  ...DEFAULT_SETTINGS,
  language: 'en',
  currency: '₴',
  currencyBefore: true,
  moneyDecimals: 2,
  groupThousands: true,
  hideAmounts: false,
  ...patch,
});

/** Locales put a no-break space between groups; a test reads it as a plain one. */
const plain = (text: string) => text.replace(/[  ]/g, ' ');

describe('formatMoney', () => {
  it('puts the minus in front of the whole amount when the currency comes first', () => {
    expect(formatMoney(settings(), -458)).toBe('−₴458');
    expect(formatMoney(settings(), -458)).not.toContain('₴-');
  });

  it('puts the minus in front of the whole amount when the currency comes after', () => {
    expect(formatMoney(settings({ currencyBefore: false }), -458)).toBe('−458 ₴');
  });

  it('writes a positive amount with the currency on either side', () => {
    expect(formatMoney(settings(), 1234.5)).toBe('₴1,234.50');
    expect(formatMoney(settings({ currencyBefore: false }), 1234.5)).toBe('1,234.50 ₴');
  });

  it('writes the bare number when no currency is chosen', () => {
    expect(formatMoney(settings({ currency: '' }), 1234.5)).toBe('1,234.50');
    expect(formatMoney(settings({ currency: '' }), -12)).toBe('−12');
  });

  it('hides the amount but keeps the currency mark on its side', () => {
    expect(formatMoney(settings({ hideAmounts: true }), 1234.5)).toBe('₴•••');
    expect(formatMoney(settings({ hideAmounts: true, currencyBefore: false }), -1234.5)).toBe('••• ₴');
  });

  it('writes both kopecks to the kopeck, never one', () => {
    // «До копейки» read «₴842,8» beside «₴3 226,25» before the shared rule.
    expect(plain(formatMoney(settings({ language: 'ru' }), 842.8))).toBe('₴842,80');
    expect(plain(formatMoney(settings({ language: 'ru' }), 1495))).toBe('₴1 495');
  });

  it('shows kopecks only when asked to', () => {
    expect(formatMoney(settings({ moneyDecimals: 2 }), 1967.25)).toBe('₴1,967.25');
    expect(formatMoney(settings({ moneyDecimals: 0 }), 1967.25)).toBe('₴1,967');
    // Whole amounts are not padded with zeros either way.
    expect(formatMoney(settings({ moneyDecimals: 2 }), 1967)).toBe('₴1,967');
  });

  it('groups thousands only when asked to', () => {
    expect(formatMoney(settings({ groupThousands: false }), 1234567.89)).toBe('₴1234567.89');
    expect(formatMoney(settings({ groupThousands: true }), 1234567.89)).toBe('₴1,234,567.89');
  });

  it('follows the language for the separators', () => {
    expect(plain(formatMoney(settings({ language: 'ru', currencyBefore: false }), -1234.5))).toBe('−1 234,50 ₴');
  });
});

describe('formatMoneyIn', () => {
  it('puts the minus in front, as the long form does', () => {
    expect(formatMoneyIn(settings(), 'PLN', -640)).toBe('−640 PLN');
  });

  it('labels the amount with the code after it', () => {
    expect(formatMoneyIn(settings(), 'EUR', 1234.5)).toBe('1,234.50 EUR');
  });

  it('hides the amount and keeps the code', () => {
    expect(formatMoneyIn(settings({ hideAmounts: true }), 'EUR', 1234.5)).toBe('••• EUR');
  });

  it('follows the decimals and grouping settings', () => {
    expect(formatMoneyIn(settings({ moneyDecimals: 0, groupThousands: false }), 'PLN', 1234.56)).toBe('1235 PLN');
  });
});

describe('formatMoneyCompact', () => {
  it('shortens and keeps the sign in front', () => {
    expect(formatMoneyCompact(settings(), 12_500)).toBe('₴12.5K');
    expect(formatMoneyCompact(settings(), -12_500)).toBe('−₴12.5K');
    expect(formatMoneyCompact(settings({ currencyBefore: false }), -12_500)).toBe('−12.5K ₴');
  });

  it('writes the bare short number without a currency', () => {
    expect(formatMoneyCompact(settings({ currency: '' }), 1_200_000)).toBe('1.2M');
  });

  it('hides the amount like the long form does', () => {
    expect(formatMoneyCompact(settings({ hideAmounts: true }), 12_500)).toBe('₴•••');
    expect(formatMoneyCompact(settings({ hideAmounts: true, currencyBefore: false }), 12_500)).toBe('••• ₴');
  });
});

describe('useMoney', () => {
  it('formats with the stored settings and reads a missing amount as zero', () => {
    held = settings({ currencyBefore: false });

    const money = useMoney();

    expect(money.format(-458)).toBe('−458 ₴');
    expect(money.format(null)).toBe('0 ₴');
    expect(money.compact(undefined)).toBe('0 ₴');
    expect(money.hideAmounts).toBe(false);
  });

  it('labels an amount with its code only when the code is one', () => {
    held = settings();

    const money = useMoney();

    expect(money.formatIn('EUR', 10)).toBe('10 EUR');
    expect(money.formatIn(null, 10)).toBe('₴10');
    expect(money.formatIn('€', undefined)).toBe('₴0');
  });
});

describe('foreignCode', () => {
  it('names a place\'s currency only where it is not the person\'s own', () => {
    // One place with no code (hryvnia) and one in złoty: the złoty keep
    // their code, where before the range's one code was missed and they
    // read as «₴640».
    expect(foreignCode('PLN', 'UAH')).toBe('PLN');
    expect(foreignCode('', 'UAH')).toBeNull();
    expect(foreignCode('UAH', 'UAH')).toBeNull();
    expect(foreignCode('uah', '')).toBeNull();
    expect(foreignCode('PLN', 'PLN')).toBeNull();
    expect(foreignCode('', 'PLN')).toBeNull();
    expect(foreignCode('UAH', 'PLN')).toBe('UAH');
    expect(foreignCode(null, 'UAH')).toBeNull();
  });
});
