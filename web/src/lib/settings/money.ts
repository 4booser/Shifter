'use client';

import { MoneyStyle, moneyText } from '@/lib/money/money';

import { useSettings } from './store';
import { Settings } from './settings';

/**
 * The person's settings as the shared money rule reads them.
 *
 * The rule itself is shared/money/money.ts, held with the server's
 * Figures.Money to shared/money/money.cases.json: «До копейки» writes a sum
 * with kopecks as «₴842,80», never «₴842,8», and a whole one as «₴1 495».
 */
export function moneyStyle(settings: Settings): MoneyStyle {
  return {
    mark: settings.currency,
    before: settings.currencyBefore,
    decimals: settings.moneyDecimals,
    group: settings.groupThousands,
    language: settings.language,
  };
}

/**
 * The same settings as the server reads them. The brief and the assistant
 * write sums inside their sentences, and the server keeps no settings, so the
 * page says how it writes money: «zł» behind the sum on the page is «zł»
 * behind it in the sentence too.
 */
export function moneyParams(settings: Settings) {
  return {
    mark: settings.currency,
    before: settings.currencyBefore,
    decimals: settings.moneyDecimals,
    group: settings.groupThousands,
    base: settings.baseCurrency,
  };
}

/** {@link moneyParams} as a query string, without the leading «&». */
export function moneyQuery(settings: Settings): string {
  return Object.entries(moneyParams(settings))
    .map(([key, value]) => `${key}=${encodeURIComponent(String(value))}`)
    .join('&');
}

/** Formats an amount with the chosen currency label. */
export function formatMoney(settings: Settings, amount: number): string {
  const { currency, currencyBefore, hideAmounts } = settings;

  // The mask keeps the currency mark so a hidden value still reads as money.
  if (hideAmounts) return currencyBefore ? `${currency}•••` : `••• ${currency}`;

  // The sign stands in front of the whole thing: «−₴458», never «₴-458».
  return moneyText(amount, moneyStyle(settings));
}

/** An amount labelled with an ISO code rather than the person's own symbol. */
export function formatMoneyIn(settings: Settings, code: string, amount: number): string {
  const { hideAmounts } = settings;

  if (hideAmounts) return `••• ${code}`;

  return moneyText(amount, { ...moneyStyle(settings), mark: code, before: false });
}

/** Short form for chart axes, where the gutter cannot grow with the number. */
export function formatMoneyCompact(settings: Settings, amount: number): string {
  const { currency, currencyBefore, hideAmounts } = settings;

  if (hideAmounts) return currencyBefore ? `${currency}•••` : `••• ${currency}`;

  // The same sign the long form uses.
  const sign = amount < 0 ? '−' : '';

  const text = Math.abs(amount).toLocaleString(settings.language, {
    notation: 'compact',
    maximumFractionDigits: 1,
  });

  if (currency === '') return `${sign}${text}`;

  return currencyBefore ? `${sign}${currency}${text}` : `${sign}${text} ${currency}`;
}

/** Hook shape: one subscription, both formatters, for components. */
export function useMoney() {
  const settings = useSettings((state) => state.settings);

  return {
    format: (amount: number | null | undefined) => formatMoney(settings, amount ?? 0),
    /** An amount in the currency it is actually in. */
    formatIn: (code: string | null | undefined, amount: number | null | undefined) =>
      code != null && code.length === 3
        ? formatMoneyIn(settings, code, amount ?? 0)
        : formatMoney(settings, amount ?? 0),
    compact: (amount: number | null | undefined) => formatMoneyCompact(settings, amount ?? 0),
    hideAmounts: settings.hideAmounts,
  };
}
