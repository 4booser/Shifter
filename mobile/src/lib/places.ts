import type * as Wire from '@/lib/api-schema';
import { t } from '@/lib/i18n';
/**
 * A place of work, as the server keeps it: its LocationDto, generated into
 * shared/api/schema.ts, with the period narrowed to the words this app knows.
 * Two fields stay optional because a place read before the server had them
 * may still be held on the phone: absent premiums_stack counted the old way
 * (the holiday rate replaces the night rate), absent city is unsaid.
 */
export interface WorkPlace extends Omit<Wire.LocationDto, 'pay_period' | 'premiums_stack' | 'city'> {
  pay_period: PayPeriod;
  /** True: a night hour on a public holiday earns both premiums. */
  premiums_stack?: boolean;
  /** The city, as its owner names it. Empty means unsaid. */
  city?: string;
}

export type PayPeriod = 'monthly' | 'semimonthly' | 'biweekly' | 'weekly';

export const PAY_PERIODS: { value: PayPeriod; label: string; day: string }[] = [
  { value: 'monthly', label: 'Раз в месяц', day: 'Число' },
  { value: 'semimonthly', label: 'Два раза', day: 'Первое число' },
  { value: 'biweekly', label: 'Раз в 2 недели', day: 'День недели' },
  { value: 'weekly', label: 'Раз в неделю', day: 'День недели' },
];

/** How a place's pay cycle reads in one line. */
export const payLine = (place: WorkPlace): string => {
  const period = PAY_PERIODS.find((entry) => entry.value === place.pay_period);

  if (period === undefined) return t('Выплаты не настроены');
  if (place.pay_period === 'monthly') return `${period.label}, ${place.pay_day}-${t('го')}`;
  if (place.pay_period === 'semimonthly') return `${period.label}: ${place.pay_day} ${t('и')} ${place.pay_day + 15}`;

  return period.label;
};

/** The whole place, ready to send back. */
export const toPlacePayload = (place: WorkPlace) => ({
  name: place.name,
  address: place.address,
  // Always sent: absent would mean «never heard of cities» and the server
  // would keep a stale one; the empty string is the explicit «unsaid».
  city: place.city ?? '',
  colour: place.colour,
  pay_period: place.pay_period,
  pay_day: place.pay_day,
  pay_anchor: place.pay_anchor,
  overtime_weekly_hours: place.overtime_weekly_hours,
  overtime_multiplier: place.overtime_multiplier,
  night_multiplier: place.night_multiplier,
  night_from: place.night_from,
  night_to: place.night_to,
  public_holiday_multiplier: place.public_holiday_multiplier,
  holiday_country: place.holiday_country,
  // Absent where the server never said: the place keeps its rule.
  premiums_stack: place.premiums_stack,
  tip_out_of_tips_percent: place.tip_out_of_tips_percent,
  tip_out_of_sales_percent: place.tip_out_of_sales_percent,
  meal_deduction: place.meal_deduction,
  tax_percent: place.tax_percent,
  tax_tips: place.tax_tips,
  holiday_percent: place.holiday_percent,
  currency: place.currency === '' ? null : place.currency,
  sales_pay_period: place.sales_pay_period === '' ? null : place.sales_pay_period,
  sales_pay_day: place.sales_pay_day,
  sales_pay_anchor: place.sales_pay_anchor,
  latitude: place.latitude,
  longitude: place.longitude,
  auto_break_after_hours: place.auto_break_after_hours,
  auto_break_minutes: place.auto_break_minutes,
  minimum_hourly: place.minimum_hourly,
  commute_minutes: place.commute_minutes,
  commute_cost: place.commute_cost,
});

/** A number typed on a phone, where a comma is as likely as a full stop. */
export const numberOf = (text: string, fallback = 0): number => {
  const value = Number(text.replace(',', '.').trim());

  return Number.isFinite(value) ? value : fallback;
};
