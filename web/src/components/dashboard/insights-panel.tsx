'use client';

import { useMemo } from 'react';

import { monthBounds, todayKey } from '@/lib/calendar/calendar-date';
import { forecastFor, forecastOfRange } from '@/lib/calendar/forecast';
import { insightsFor } from '@/lib/calendar/insights-feed';
import { stagger } from '@/lib/fx';
import { useI18n } from '@/lib/i18n';
import { useMoney } from '@/lib/settings/money';
import { summaryRange, useCalendar } from '@/lib/store/calendar';

const WEEKDAY_KEYS = ['Sundays', 'Mondays', 'Tuesdays', 'Wednesdays', 'Thursdays', 'Fridays', 'Saturdays'];

/** Substitutes {name} placeholders after translation. */
export function fill(text: string, vars: Record<string, string>): string {
  return text.replace(/\{(\w+)\}/g, (whole, name: string) => vars[name] ?? whole);
}

/** What the numbers are quietly saying, as a row of cards. */
export function InsightsPanel() {
  const { t, lang } = useI18n();
  const { format } = useMoney();
  const summary = useCalendar((state) => state.summary);
  const previous = useCalendar((state) => state.previousSummary);
  const days = useCalendar((state) => state.days);

  const insights = useMemo(() => {
    const today = todayKey();

    /* Прогноз строится по тому месяцу, чью сводку мы держим. */
    const first = summary.days[0]?.date ?? today;
    const bounds = monthBounds(first);
    // Where the summary is that very month, the whole response, so the
    // insight projects the sum the «Heading for» tile shows.
    const shown = summaryRange();
    const forecast =
      shown.from === bounds.from && shown.to === bounds.to
        ? forecastOfRange(summary, bounds.from, bounds.to)
        : forecastFor(summary.days, bounds.from, bounds.to);

    return insightsFor({
      summary,
      previous,
      forecast,
      days: [...days.values()],
      today,
      weekdayNames: WEEKDAY_KEYS.map((key) => t(key)),
      formatMoney: format,
      formatNumber: (value) => value.toLocaleString(lang, { maximumFractionDigits: 1 }),
    }).slice(0, 3);
  }, [summary, previous, days, t, lang, format]);

  if (insights.length === 0) return null;

  return (
    /* Under the calendar on a phone, as the tips ribbon is. */
    <div className="grid gap-2 max-sm:order-1 sm:grid-cols-2 lg:grid-cols-3">
      {insights.map((insight, index) => (
        <div key={insight.id} className="insight reveal" data-tone={insight.tone} style={stagger(index + 8)}>
          <span className="text-[1.1rem] leading-none">{insight.icon}</span>
          <span>{fill(t(insight.key), insight.vars)}</span>
        </div>
      ))}
    </div>
  );
}
