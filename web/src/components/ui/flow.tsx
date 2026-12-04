'use client';

import NumberFlow from '@number-flow/react';

import { fractionDigits } from '@/lib/money/money';
import { useSettings } from '@/lib/settings/store';

/** A KPI number that travels to its new value instead of teleporting. */
export function FlowMoney({
  value,
  className,
  mark,
}: {
  value: number | null | undefined;
  className?: string;
  /** The mark this amount is actually in, where it is not the label the person picked for wages. */
  mark?: string;
}) {
  const settings = useSettings((state) => state.settings);
  const { hideAmounts } = settings;
  const currency = mark ?? settings.currency;
  const currencyBefore = settings.currencyBefore;

  // The mask keeps the currency mark so a hidden value still reads as money —
  // and never mounts the animated element, so nothing can flash a real digit.
  if (hideAmounts) {
    return (
      <span className={`tabular ${className ?? ''}`.trim()}>
        {currencyBefore ? `${currency}•••` : `••• ${currency}`}
      </span>
    );
  }

  // The sign stands in front of the whole thing — «−₴458», never «₴-458» —
  // matching formatMoney, which learned this the same night.
  const amount = value ?? 0;
  const sign = amount < 0 ? '−' : '';
  // The shared money rule: a sum with kopecks shows all of them, a whole one
  // none, so the animated figure lands on what formatMoney writes beside it.
  const digits = fractionDigits(amount, settings.moneyDecimals);

  return (
    <NumberFlow
      className={`tabular ${className ?? ''}`.trim()}
      value={Math.abs(amount)}
      locales={settings.language}
      format={{
        minimumFractionDigits: digits,
        maximumFractionDigits: digits,
        useGrouping: settings.groupThousands,
      }}
      prefix={currencyBefore && currency !== '' ? `${sign}${currency}` : sign === '' ? undefined : sign}
      suffix={!currencyBefore && currency !== '' ? ` ${currency}` : undefined}
    />
  );
}
