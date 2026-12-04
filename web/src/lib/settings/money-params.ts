import { Settings } from './settings';

// Apart from money.ts on purpose: that module rides with every page that
// writes a sum, and only the two pages whose sentences the server writes
// need these.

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
