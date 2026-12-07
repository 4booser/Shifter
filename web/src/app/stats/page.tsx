'use client';

import Link from 'next/link';
import { useEffect, useMemo, useState } from 'react';

import { earnedInRange } from '@/lib/calendar/earned';
import { calendarApi } from '@/lib/api/calendar';
import { apiErrorMessage, isAbort } from '@/lib/api/http';
import { addMonths, currentMonth, formatPeriod, fromKey, keysBetween, monthBounds, sentenceCase, shiftDays, todayKey } from '@/lib/calendar/calendar-date';
import { seasonalIndex, yearShape } from '@/lib/calendar/seasonality';
import { awayDaysOf, forecastOfRange, paceToGoal, projectionSeries } from '@/lib/calendar/forecast';
import { averagesFor } from '@/lib/calendar/insights';
import {
  DaysResponse,
  MonthlyResponse,
  DeductionSplit,
  EMPTY_SUMMARY,
  ExpenseSplit,
  Goal,
  Raise,
  placeName,
} from '@/lib/calendar/models';
import { delta, median, weekdayTotals } from '@/lib/calendar/stats-math';
import { goalOver } from '@/lib/goals/goal-target';
import { niceCeiling } from '@/lib/charts/math';
import { Sheet, buildXlsx, downloadBlob } from '@/lib/export/xlsx';
import { currentCardTheme, drawShareCard } from '@/lib/export/share-card';
import { drawStoryCard } from '@/lib/export/story-card';
import { useI18n } from '@/lib/i18n';
import { roundHours } from '@/lib/i18n/hours';
import { formatMoney, formatMoneyCompact, formatMoneyIn } from '@/lib/settings/money';
import { useSettings } from '@/lib/settings/store';
import { Shell } from '@/components/layout/shell';
import { useReveal } from '@/lib/fx';
import { GoalsModal } from '@/components/dashboard/modals/goals-modal';
import { RhythmCard } from '@/components/stats/rhythm';
import { CitiesCard } from '@/components/stats/cities';
import { RecordsHealthCard } from '@/components/stats/records-health';
import { YearHeat } from '@/components/stats/year-heat';
import { Panel } from '@/components/stats/panel';
import { TrophyShelf } from '@/components/stats/trophies';
import { hourDial, rateTrend, waterfall, weekBands } from '@/lib/charts/report-math';
import { Bars, ClockRing, MoneyFlow } from '@/components/charts/glass-charts';
import { AreaChart, Plot } from '@/components/charts/charts';
import { Alert, CountUp, Delta, Money, Segmented } from '@/components/ui/bits';
import { FlowMoney } from '@/components/ui/flow';
import { Icon } from '@/components/ui/icon';
import { useTitle } from '@/lib/use-title';
import { useLoad } from '@/lib/use-load';
import { LoadFailed } from '@/components/ui/load-failed';
import { Skeleton, SkeletonRows } from '@/components/ui/skeleton';
import { ConfettiBurst } from '@/components/ui/confetti';

type PresetId = 'month' | 'previous' | '3m' | '6m' | 'year' | 'all' | 'custom';

const ALL_TIME = { from: '2000-01-01', to: '2099-12-31' };

/** What a fine was for. */
/** How the rate is quoted, printed after the two numbers. */
const PERIOD_SUFFIX: Record<Raise['period'], string> = {
  hour: '/hour',
  day: '/day',
  week: '/week',
  month: '/month',
};

/** What the work cost, as opposed to what the venue took off somebody. */
const EXPENSE_LABEL: Record<ExpenseSplit['kind'], string> = {
  transport: 'Getting there',
  uniform: 'Uniform',
  tools: 'Tools',
  food: 'Food at work',
  training: 'Training',
  other: 'Something else',
};

const REASON_LABEL: Record<DeductionSplit['reason'], string> = {
  shortfall: 'Till came up short',
  breakage: 'Breakage',
  late: 'Turned up late',
  waste: 'Waste',
  uniform: 'Uniform',
  other: 'Something else',
  unsaid: 'Not said',
};

/** What the one weekday card is showing. */
type WeekMode = 'money' | 'hours' | 'rate';

const WEEK_MODES: { id: WeekMode; label: string }[] = [
  { id: 'money', label: 'Money' },
  { id: 'hours', label: 'Hours' },
  { id: 'rate', label: 'The rate' },
];

/** A table's column heading, quiet and the same in all three tables here. */
const TH = 'px-4 py-2 text-[0.66rem] font-bold uppercase tracking-widest text-faint';

/** 18.5 → «18:30». The same reading the week bands were drawn with. */
const clockAt = (value: number) => {
  const hour = Math.floor(value) % 24;
  const minute = Math.round((value % 1) * 60);

  return `${hour}:${`${minute}`.padStart(2, '0')}`;
};

/** The clock, in the four stretches anybody actually names. */
const DAY_PARTS: { label: string; from: number; to: number }[] = [
  { label: 'Morning', from: 6, to: 12 },
  { label: 'Daytime', from: 12, to: 18 },
  { label: 'Evening', from: 18, to: 24 },
  { label: 'After midnight', from: 0, to: 6 },
];

const PRESETS: { id: PresetId; label: string }[] = [
  { id: 'month', label: 'This month' },
  { id: 'previous', label: 'Last month' },
  { id: '3m', label: 'Last 3 months' },
  { id: '6m', label: 'Last 6 months' },
  { id: 'year', label: 'This year' },
  { id: 'all', label: 'All time' },
];

export default function StatsPage() {
  return (
    <Shell>
      <Stats />
    </Shell>
  );
}

function Stats() {
  const { t, n, lang, hrs } = useI18n();

  useTitle('Statistics');
  const revealHost = useReveal<HTMLDivElement>();
  const settings = useSettings((state) => state.settings);
  const formatWith = (code: string, amount: number) => formatMoneyIn(settings, code, amount);

  /** A place with no currency set earns in whatever the app is set to, which is the base — the same rule the… */
  const currencyOf = (place: { currency: string }) =>
    place.currency.length === 3 ? place.currency : settings.baseCurrency;

  const [preset, setPreset] = useState<PresetId>(
    (PRESETS.some((entry) => entry.id === settings.statsPeriod) ? settings.statsPeriod : 'month') as PresetId,
  );
  const [customFrom, setCustomFrom] = useState(monthBounds(todayKey()).from);
  const [customTo, setCustomTo] = useState(monthBounds(todayKey()).to);
  /**
   * Three years back and this one, a month at a time and their days in brief,
   * in one read: the twelve months, the shape of the year and the year's
   * squares are all drawn from it. 'failed' where it could not be read.
   */
  const [monthly, setMonthly] = useState<MonthlyResponse | 'failed' | null>(null);
  const [goals, setGoals] = useState<Goal[]>([]);
  const [goalsOpen, setGoalsOpen] = useState(false);
  const [weekMode, setWeekMode] = useState<WeekMode>('money');
  const [error, setError] = useState<string | null>(null);
  /** Counted up by "try again", so the page's other reads go again with the period. */
  const [again, setAgain] = useState(0);
  const [exporting, setExporting] = useState(false);

  const range = useMemo(() => {
    const now = currentMonth();
    const first = `${now.year}-${`${now.month}`.padStart(2, '0')}-01`;
    const shift = (deltaMonths: number) => {
      const shifted = addMonths(now, deltaMonths);

      return `${shifted.year}-${`${shifted.month}`.padStart(2, '0')}-01`;
    };

    switch (preset) {
      case 'previous':
        return monthBounds(shift(-1));
      case '3m':
        return { from: monthBounds(shift(-2)).from, to: monthBounds(first).to };
      case '6m':
        return { from: monthBounds(shift(-5)).from, to: monthBounds(first).to };
      case 'year':
        return { from: `${now.year}-01-01`, to: `${now.year}-12-31` };
      case 'all':
        return ALL_TIME;
      case 'custom':
        return customFrom <= customTo ? { from: customFrom, to: customTo } : { from: customTo, to: customFrom };
      default:
        return monthBounds(first);
    }
  }, [preset, customFrom, customTo]);

  const loadGoals = () => void calendarApi.goals().then(setGoals).catch(() => setGoals([]));

  useEffect(loadGoals, [again]);

  useEffect(() => {
    const now = currentMonth();

    // A load started by "Try again" may finish before the one it replaced;
    // only the latest lands.
    let current = true;

    // To the end of this month, so its shifts still ahead are in its planned.
    void calendarApi
      .monthly(`${now.year - 3}-01-01`, monthBounds(todayKey()).to)
      .then((read) => {
        if (current) setMonthly(read);
      })
      .catch(() => {
        if (current) setMonthly('failed');
      });

    return () => {
      current = false;
    };
  }, [again]);

  const history = useMemo(() => (monthly === null || monthly === 'failed' ? [] : monthly.days), [monthly]);

  // The period and the window before it, read together and only for the
  // range on screen now: a slow "all time" still on its way when somebody
  // picks "this month" is cancelled, not left to land on top of the month.
  const period = useLoad(
    async (signal) => {
      const { from, to } = range;
      // The window immediately before, same length, so "vs previous" compares like with like whatever the preset.
      const lived = to > todayKey() ? todayKey() : to;
      const span = Math.max(1, keysBetween(from, lived).length);
      const previousTo = shiftDays(from, -1);

      const [summary, previous] = await Promise.all([
        // The base is asked for on this page alone: it is where somebody goes to see a period as one number, and the…
        calendarApi.days(from, to, { base: settings.baseCurrency, signal }),
        // Only the arrows depend on it, so a failure costs them and nothing else.
        calendarApi.days(shiftDays(previousTo, -(span - 1)), previousTo, { signal }).catch((caught: unknown) => {
          if (isAbort(caught)) throw caught;

          return EMPTY_SUMMARY;
        }),
      ]);

      return { summary, previous };
    },
    [range, settings.baseCurrency],
  );
  const summary = period.data?.summary ?? EMPTY_SUMMARY;
  const previous = period.data?.previous ?? EMPTY_SUMMARY;

  // Twelve months ending with this one, each reckoned by the server on its
  // own: overtime and period wages are computed per range and would smear
  // across the boundaries of one long one. A read that failed leaves each
  // month a row that says it could not be read, rather than no card at all.
  const { trendRaw, trendParts } = useMemo(() => {
    if (monthly === null) return { trendRaw: [], trendParts: [] };

    const anchor = currentMonth();
    const twelve = Array.from({ length: 12 }, (_, index) => addMonths(anchor, index - 11));
    const byMonth = new Map(monthly === 'failed' ? [] : monthly.months.map((month) => [month.month, month]));
    const read = twelve.map((month) => ({
      label: new Intl.DateTimeFormat(lang, { month: 'short' }).format(new Date(month.year, month.month - 1, 1)),
      totals: byMonth.get(`${month.year}-${`${month.month}`.padStart(2, '0')}`),
    }));

    return {
      trendRaw: read.map(({ label, totals }) =>
        totals === undefined
          ? { label, earned: 0, planned: 0, hours: 0, missing: true }
          : { label, earned: totals.total_earned, planned: totals.planned_earned, hours: totals.hours, missing: false },
      ),
      trendParts: read.flatMap(({ label, totals }) =>
        totals === undefined
          ? []
          : [
              {
                label,
                shifts: totals.shifts_earned + totals.period_earned + totals.overtime_earned + totals.premium_earned,
                sales: totals.sales_earned,
                tips: totals.tips_earned,
              },
            ],
      ),
    };
  }, [monthly, lang]);

  // The year in squares: the days of the last 53 weeks out of the same read.
  const heatDays = useMemo(() => {
    if (monthly === null) return null;
    if (monthly === 'failed') return [];

    const today = todayKey();
    const start = new Date(`${today}T12:00:00`);

    start.setDate(start.getDate() - 53 * 7);

    const from = start.toISOString().slice(0, 10);

    return monthly.days
      .filter((day) => day.date >= from && day.date <= today)
      .map((day) => ({ date: day.date, earned: day.earned }));
  }, [monthly]);

  // ==== Derived ====

  const averages = averagesFor(summary);
  const beforeAverages = averagesFor(previous);

  const active = preset === 'all' ? null : goalOver(goals, range.from, range.to);
  const goalProgress =
    active === null
      ? null
      : {
          target: active.target,
          note: active.goal?.note ?? null,
          percent: Math.min(100, (summary.total_earned / active.target) * 100),
          remaining: Math.max(0, active.target - summary.total_earned),
          reached: summary.total_earned >= active.target,
        };

  // The month's own history, where there is enough of it.
  const season = useMemo(() => {
    if (!range.from.startsWith(range.to.slice(0, 4))) return null;

    return seasonalIndex(yearShape(history, todayKey()), Number(range.from.slice(5, 7)));
  }, [history, range]);

  // Leave and sickness are days the person is not available, not days they
  // failed to earn; the wage no day carries is in the figure too. The same
  // rule the dashboard tile and the day's summary use, so a calendar month
  // projects to one sum wherever it is read.
  const forecast = forecastOfRange(summary, range.from, range.to, season);
  const waterfallSteps = useMemo(() => waterfall(summary), [summary]);
  const bands = useMemo(() => weekBands(summary.days), [summary.days]);
  const dial = useMemo(() => hourDial(summary.days), [summary.days]);
  const rate = useMemo(
    () =>
      rateTrend(summary.days).map((point) => ({
        label: `${point.week.slice(8)}.${point.week.slice(5, 7)}`,
        value: point.perHour,
        hours: point.hours,
      })),
    [summary.days],
  );
  const dialTotal = dial.reduce((sum, value) => sum + value, 0);
  const pace = paceToGoal(forecast, active?.target ?? null);

  // Each day with its overtime and its share of a wage, so the line ends on
  // the range's earned and runs into the projection without a step.
  const cumulative = useMemo(() => {
    const byDate = new Map(summary.days.map((day) => [day.date, earnedInRange(day)]));
    const keys = keysBetween(range.from, range.to);
    let running = 0;

    // Beyond a quarter, daily points on the full axis stop reading.
    if (keys.length > 120) {
      return [...byDate.entries()]
        .sort(([a], [b]) => a.localeCompare(b))
        .map(([key, value]) => ({ label: key.slice(5), value: (running += value) }));
    }

    return keys.map((key) => ({ label: key.slice(8), value: (running += byDate.get(key) ?? 0) }));
  }, [summary.days, range]);

  const cumulativePrevious = useMemo(() => {
    const days = [...previous.days].sort((a, b) => a.date.localeCompare(b.date));

    if (days.length < 2) return [];

    let running = 0;

    return days.map((day) => ({ label: day.date.slice(5), value: (running += earnedInRange(day)) }));
  }, [previous.days]);

  const projection = forecast.live ? projectionSeries(summary.days, range.from, range.to, forecast, awayDaysOf(summary)) : [];

  const weekdays = weekdayTotals(summary.days);

  /** The seven rows the weekday card draws, whichever mode it is in. */
  const weekRows = useMemo(() => {
    const byDay = new Map(bands.map((band) => [band.weekday, band]));

    return weekdays
      .map((day, weekday) => {
        const band = byDay.get(weekday);

        return {
          weekday,
          money: day.value,
          hours: band?.hours ?? 0,
          rate: band?.perHour ?? 0,
          count: band?.count ?? 0,
          from: band?.from ?? null,
          to: band?.to ?? null,
        };
      })
      .filter((row) => row.money !== 0 || row.hours > 0);
  }, [weekdays, bands]);

  /** Months with nothing in them are not drawn at all — see the card. */
  /* Месяц со своим составом в одной строке. */
  const months = useMemo(
    () =>
      trendRaw
        .map((month, index) => {
          const parts = trendParts.find((entry) => entry.label === month.label);
          const whole = Math.max(1, (parts?.shifts ?? 0) + (parts?.sales ?? 0) + (parts?.tips ?? 0));

          return {
            ...month,
            current: index === trendRaw.length - 1,
            parts: parts === undefined
              ? null
              : {
                  shifts: (parts.shifts / whole) * 100,
                  sales: (parts.sales / whole) * 100,
                  tips: (parts.tips / whole) * 100,
                },
          };
        })
        .filter((month) => month.earned !== 0 || month.missing),
    [trendRaw, trendParts],
  );

  const dayParts = useMemo(
    () =>
      DAY_PARTS.map((part) => {
        let value = 0;

        for (let hour = part.from; hour < part.to; hour += 1) value += dial[hour];

        return { label: part.label, value };
      }),
    [dial],
  );

  const peakPart = Math.max(...dayParts.map((part) => part.value));
  const monthPeak = Math.max(1, ...months.map((month) => month.earned));
  const weekPeak = Math.max(
    1,
    ...weekRows.map((row) => (weekMode === 'money' ? row.money : weekMode === 'hours' ? row.hours : row.rate)),
  );

  /* «Понедельник», not «Пн», and not a dictionary key either: a weekday's own name is what Intl is for, and three… */
  const weekdayName = (weekday: number) =>
    sentenceCase(
      new Intl.DateTimeFormat(lang, { weekday: 'long' }).format(new Date(2024, 0, 1 + weekday)),
      lang,
    );

  const heatValues = useMemo(() => new Map(summary.days.map((day) => [day.date, day.earned])), [summary.days]);

  /* Null, not nought. */
  const earningDays = summary.days.map((day) => day.earned).filter((value) => value > 0);
  const dayMedian = earningDays.length === 0 ? null : median(earningDays);

  const bestDay = useMemo(() => {
    if (summary.days.length === 0) return null;

    const best = summary.days.reduce((top, day) => (day.earned > top.earned ? day : top));

    return best.earned > 0 ? best : null;
  }, [summary.days]);

  /** Sources ranked, and the same five as shares of one whole. */
  const sources = [
    // The percentage comes out of the shifts figure it already sits inside: hidden there it cannot be seen to be…
    { name: 'Shifts', value: summary.shifts_earned - summary.revenue_earned },
    { name: 'Percentage', value: summary.revenue_earned },
    { name: 'Overtime', value: summary.overtime_earned },
    { name: 'Premiums', value: summary.premium_earned },
    { name: 'Salary', value: summary.period_earned },
    { name: 'Sales', value: summary.sales_earned },
    { name: 'Tips', value: summary.tips_earned },
  ].filter((row) => row.value > 0);
  const sourceTotal = sources.reduce((sum, row) => sum + row.value, 0);
  const SOURCE_TINTS = [
    'var(--s1)',
    'var(--s2)',
    'var(--s3)',
    'var(--s4)',
    'var(--s5)',
    'var(--accent)',
    'var(--warn)',
  ];

  const mixMax = niceCeiling(Math.max(1, ...trendParts.map((month) => month.shifts + month.sales + month.tips)));

  const tipsSplit = useMemo(() => {
    let cash = 0;
    let total = 0;

    for (const day of summary.days) {
      total += day.tips ?? 0;
      cash += day.tips_cash ?? 0;
    }

    if (total <= 0) return null;

    const card = Math.max(0, total - cash);

    return { cash, card, total, cashShare: (cash / total) * 100 };
  }, [summary.days]);

  const topShifts = useMemo(() => {
    const totals = new Map<string, { name: string; value: number; hours: number }>();

    for (const day of summary.days) {
      for (const entry of day.shifts) {
        if (!entry.worked) continue;

        const bucket = totals.get(entry.name) ?? { name: entry.name, value: 0, hours: 0 };

        bucket.value += entry.earned;
        bucket.hours += entry.hours;
        totals.set(entry.name, bucket);
      }
    }

    const rows = [...totals.values()].sort((a, b) => b.value - a.value || b.hours - a.hours).slice(0, 6);
    const anyPaid = rows.some((row) => row.value > 0);
    const top = Math.max(1, ...rows.map((row) => (anyPaid && row.value > 0 ? row.value : 0)));
    const topHours = Math.max(1, ...rows.map((row) => row.hours));

    // A per-period wage earns nothing per shift; its hours carry the bar.
    return rows.map((row) => ({
      ...row,
      byPeriod: row.value === 0 && row.hours > 0,
      share: row.value > 0 ? (row.value / top) * 100 : (row.hours / topHours) * 100,
    }));
  }, [summary.days]);

  const byStartHour = useMemo(() => {
    const totals = new Map<number, { earned: number; count: number }>();

    for (const day of summary.days) {
      for (const entry of day.shifts) {
        if (!entry.worked) continue;

        const hour = Number(entry.start_time.slice(0, 2));

        if (Number.isNaN(hour)) continue;

        const bucket = totals.get(hour) ?? { earned: 0, count: 0 };

        bucket.earned += entry.earned;
        bucket.count += 1;
        totals.set(hour, bucket);
      }
    }

    if (totals.size < 2) return [];

    const rows = [...totals.entries()].map(([hour, bucket]) => ({ hour, ...bucket })).sort((a, b) => a.hour - b.hour);
    const raw = Math.max(1, ...rows.map((row) => row.earned));
    const top = niceCeiling(raw);

    return rows.map((row) => ({
      ...row,
      label: `${`${row.hour}`.padStart(2, '0')}:00`,
      height: Math.max(2, (row.earned / top) * 100),
      best: row.earned === raw,
      max: top,
    }));
  }, [summary.days]);

  const comparison = summary.by_location.length >= 2 ? summary.by_location : null;

  // The travel column only appears once somebody has said how far a place is.
  const anyCommute = (comparison ?? []).some((place) => place.commute != null);

  // ==== Exports ====

  const exportPng = () => {
    setExporting(true);

    drawShareCard(
      {
        title: t('Statistics'),
        period: formatPeriod(range.from, range.to, lang),
        summary,
        format: (value) => formatMoney(settings, value),
        number: (value) => value.toLocaleString(lang, { maximumFractionDigits: 1 }),
        labels: {
          earned: t('Earned'),
          net: t('After tax'),
          hours: t('Hours'),
          days: t('Days worked'),
          perHour: t('Average hourly'),
          byDay: t('By day'),
          shifts: t('Shifts'),
          salary: t('Salary'),
          sales: t('Sales'),
          tips: t('Tips'),
          overtime: t('Overtime hours'),
          planned: t('Still planned'),
          places: t('Places'),
          worked: t('Worked'),
        },
      },
      currentCardTheme(),
    )
      .then((blob) => downloadBlob(`shifter-${range.from}.png`, blob))
      .catch((caught) => setError(apiErrorMessage(caught)))
      .finally(() => setExporting(false));
  };

  /** The same period, shaped for a phone screen and a feed. */
  const exportStory = () => {
    setExporting(true);

    const byWeekday = new Array(7).fill(0) as number[];

    for (const day of summary.days) {
      byWeekday[(fromKey(day.date).getDay() + 6) % 7] += day.earned;
    }

    const peak = Math.max(1, ...byWeekday);
    const best = [...summary.days].sort((a, b) => b.earned - a.earned)[0];
    const lines = [
      averages.perHour !== null && averages.perHour > 0
        ? `${t('Per hour')}: ${formatMoney(settings, averages.perHour)}`
        : null,
      best !== undefined && best.earned > 0
        ? `${t('Best day')}: ${formatMoney(settings, best.earned)}`
        : null,
      summary.tips_earned > 0 ? `${t('Tips')}: ${formatMoney(settings, summary.tips_earned)}` : null,
      // Never fewer than three: a card with a hole in it reads as broken.
      `${t('Days worked')}: ${summary.days_worked}`,
      summary.hours > 0 ? `${t('Hours')}: ${hrs(summary.hours)}` : null,
    ].filter((line): line is string => line !== null);

    void drawStoryCard(
      {
        period: preset === 'month' ? new Intl.DateTimeFormat(lang, { month: 'long' }).format(fromKey(range.from)) : `${range.from.slice(8)}.${range.from.slice(5, 7)} — ${range.to.slice(8)}.${range.to.slice(5, 7)}`,
        earned: formatMoney(settings, summary.total_earned),
        meta: `${n(summary.days_worked, 'shifts')} · ${n(roundHours(summary.hours), 'hours')}`,
        lines,
        rhythm: byWeekday.map((value) => value / peak),
        brand: 'shifter.ink',
      },
      currentCardTheme(),
    )
      .then((blob) => downloadBlob(`shifter-story-${range.from}.png`, blob))
      .catch((caught) => setError(apiErrorMessage(caught)))
      .finally(() => setExporting(false));
  };

  const exportXlsx = () => {
    const overview: Sheet = {
      name: t('Statistics').slice(0, 28),
      rows: [
        [t('Period'), formatPeriod(range.from, range.to, lang)],
        [t('Earned'), summary.total_earned],
        [t('Still planned'), summary.planned_earned],
        [t('Hours'), summary.hours],
        [t('Overtime'), summary.overtime_earned],
        [t('Premiums'), summary.premium_earned],
        [t('Percentage'), summary.revenue_earned],
        [t('Salary'), summary.period_earned],
        [t('Sales'), summary.sales_earned],
        [t('Tips'), summary.tips_earned],
        [t('Tip-out'), summary.tip_out],
        [t('Days worked'), summary.days_worked],
        [t('Paid'), summary.paid],
        [t('Difference from take-home'), summary.difference],
        [t('Projected by period end'), Math.round(forecast.projected)],
      ],
    };

    const days: Sheet = {
      name: t('By day').slice(0, 28),
      rows: [
        [t('Period'), t('Shifts'), t('Hours'), t('Worked'), t('Sales'), t('Tips'), t('Earned'), t('Overtime'), t('Wage share'), t('Still planned'), t('Note')],
        ...summary.days.map((day) => [
          day.date,
          day.shifts.map((entry) => entry.name).join(' + '),
          day.shifts.reduce((total, entry) => total + entry.hours, 0),
          day.shifts.every((entry) => entry.worked) ? 'yes' : 'partly',
          day.sales.reduce((total, entry) => total + entry.earned, 0),
          day.tips ?? 0,
          day.earned,
          day.overtime ?? 0,
          day.salary ?? 0,
          day.planned,
          day.note ?? '',
        ]),
      ],
    };

    const places: Sheet = {
      name: t('By place of work').slice(0, 28),
      rows: [
        [t('Place of work'), t('Days worked'), t('Hours'), t('Earned'), t('Tips'), t('Sales'), t('Tip-out'), t('Per hour')],
        ...summary.by_location.map((place) => [
          placeName(place, t('No place set')),
          place.days_worked,
          place.hours,
          place.earned,
          place.tips,
          place.sales,
          place.tip_out,
          place.per_hour,
        ]),
      ],
    };

    downloadBlob(`shifter-${range.from}-${range.to}.xlsx`, buildXlsx([overview, days, places]));
  };

  return (
    <div ref={revealHost} className="flex flex-col gap-4">
      {/* ==== Range picker + exports ==== */}
      <div className="flex flex-wrap items-center gap-2">
        <h1 className="mr-2 text-[1.3rem] font-bold tracking-tight">{t('Statistics')}</h1>
        <Segmented
          className="flex-wrap"
          label={t('Period')}
          value={preset}
          options={PRESETS.map((entry) => ({ value: entry.id, label: t(entry.label) }))}
          onChange={setPreset}
        />
        <input
          type="date"
          aria-label={t('From')}
          className="field-input !w-36"
          value={customFrom}
          onChange={(event) => {
            setCustomFrom(event.target.value);
            setPreset('custom');
          }}
        />
        <input
          type="date"
          aria-label={t('To')}
          className="field-input !w-36"
          value={customTo}
          onChange={(event) => {
            setCustomTo(event.target.value);
            setPreset('custom');
          }}
        />
        {/* flex-wrap: пять кнопок в ряд не помещаются в телефон, и панель уезжала за правый край — страница получала… */}
        <span className="ml-auto flex flex-wrap gap-1.5">
          <Link href="/report" className="btn btn-sm">
            <Icon name="note" size={13} />
            {t('Report')}
          </Link>
          <Link href="/compare" className="btn btn-sm">
            <Icon name="swap" size={13} />
            {t('Compare')}
          </Link>
          <button type="button" className="btn btn-sm" disabled={exporting} onClick={exportPng}>
            <Icon name="download" size={13} />
            PNG
          </button>
          <button
            type="button"
            className="btn btn-sm"
            disabled={exporting}
            title={t('A 9:16 card for stories')}
            onClick={exportStory}
          >
            <Icon name="phone" size={13} />
            {t('Story')}
          </button>
          <button type="button" className="btn btn-sm" onClick={exportXlsx}>
            <Icon name="download" size={13} />
            XLSX
          </button>
        </span>
      </div>

      {error && <Alert onDismiss={() => setError(null)}>{error}</Alert>}

      {/* Until the period is read nothing below may speak: its zeros read as
          a stretch with nothing earned in it. A switch of period keeps the
          last figures, dimmed, until the new ones arrive. */}
      {period.status === 'error' ? (
        <LoadFailed
          message={apiErrorMessage(period.error)}
          onRetry={() => {
            setAgain((count) => count + 1);
            period.retry();
          }}
        />
      ) : period.data === null ? (
        <StatsLoading />
      ) : (
      <div
        className={`flex flex-col gap-4 transition-opacity ${period.status === 'loading' ? 'opacity-60' : ''}`}
        aria-busy={period.status === 'loading'}
      >

      {/* ==== The band of figures: one filled, five quiet ==== */}
      <div className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-6">
        {/* Where the range mixes currencies the plain sum is hryvnia and zloty added together as if they were the same… */}
        <Tile
          hero
          icon="coins"
          label={t('Earned')}
          delta={summary.conversion === null ? delta(summary.total_earned, previous.total_earned) : null}
          fit={
            summary.conversion === null
              ? formatMoney(settings, summary.total_earned)
              : `≈ ${formatWith(summary.conversion.base_currency, summary.conversion.total_earned)}`
          }
        >
          {/* Не earnedTone: на залитой акцентом плитке зелёный и красный — пара нечитаемых тёмных пятен, а знак минуса… */}
          {summary.conversion === null ? (
            <CountUp value={summary.total_earned} className="tile-value" />
          ) : (
            <span className="tile-value">
              ≈ {formatWith(summary.conversion.base_currency, summary.conversion.total_earned)}
            </span>
          )}
        </Tile>
        {/* «Отработанные», not «Часы»: the calendar's tile counts the whole month including what is still booked, and… */}
        <Tile icon="clock" label={t('Hours worked')} delta={delta(summary.hours, previous.hours)}>
          <CountUp value={summary.hours} format={hrs} className="tile-value" />
        </Tile>
        <Tile
          icon="calendar"
          label={t('Per working day')}
          delta={delta(averages.perDay, beforeAverages.perDay)}
          fit={formatMoney(settings, averages.perDay)}
        >
          <FlowMoney value={averages.perDay} className="tile-value" />
        </Tile>
        <Tile
          icon="spark"
          label={t('Per hour')}
          delta={
            averages.perHour === null || beforeAverages.perHour === null
              ? null
              : delta(averages.perHour, beforeAverages.perHour)
          }
          fit={averages.perHour === null ? undefined : formatMoney(settings, averages.perHour)}
        >
          {averages.perHour === null ? (
            <span className="tile-value">—</span>
          ) : (
            <FlowMoney value={averages.perHour} className="tile-value" />
          )}
        </Tile>
        <Tile icon="chart" label={t('Median day')} delta={null} fit={dayMedian === null ? undefined : formatMoney(settings, dayMedian)}>
          {dayMedian === null ? (
            <span className="tile-value">—</span>
          ) : (
            <FlowMoney value={dayMedian} className="tile-value" />
          )}
        </Tile>
        <Tile icon="check" label={t('Days worked')} delta={delta(summary.days_worked, previous.days_worked)}>
          <span className="tile-value">{summary.days_worked}</span>
        </Tile>
      </div>

      {/* ==== The period's climb, and the goal beside it ==== */}
      {/* items-start: цель без заданной суммы — это одна строка подсказки, и растянутая под высокий график она… */}
      {/* Справа — две карточки, а не одна. */}
      {/* Без items-start: пусть ряд равняет обе колонки, а Panel растянет содержимое — иначе пустое поле просто… */}
      <div className="grid gap-4 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <Panel
          title={t('Earned over the period')}
          hint={
            forecast.live
              ? forecast.seasonal === null
                // An estimate, so in whole money: kopecks on a guess claim a precision it has not got.
                ? `${t('Projected by period end')}: ${formatMoney(settings, Math.round(forecast.projected))}`
                // Both, because they disagree for a reason worth reading.
                : `${t('Projected by period end')}: ${formatMoney(settings, Math.round(forecast.projected))}`
                  + ` · ${t('with the season')}: ${formatMoney(settings, Math.round(forecast.seasonal))}`
              : undefined
          }
          /* Легенда переехала в шапку карточки: под графиком она стояла
             третьей строкой мелкого текста и читалась как подпись к оси. */
          action={
            <span className="field-hint flex flex-wrap items-center gap-x-3 gap-y-1">
              <span className="flex items-center gap-1.5">
                <span className="h-0.5 w-4 rounded bg-(--accent)" /> {t('This period')}
              </span>
              {cumulativePrevious.length > 1 && (
                <span className="flex items-center gap-1.5">
                  <span className="h-0.5 w-4 rounded bg-faint" /> {t('Previous period')}
                </span>
              )}
              {active !== null && (
                <span className="flex items-center gap-1.5">
                  <span className="h-0.5 w-4 rounded bg-good" /> {t('Goal')}
                </span>
              )}
            </span>
          }
        >
          <AreaChart
            points={cumulative}
            projection={projection}
            comparison={cumulativePrevious}
            goal={active?.target ?? null}
            emptyNote={t('Nothing earned in this stretch yet.')}
          />
        </Panel>

        <div className="flex flex-col gap-4">
        <Panel
          title={t('Goal')}
          /* Заданная цель тянется на всю высоту графика рядом — иначе под ней остаётся полоса пустоты в треть экрана. */
          className={goalProgress === null ? undefined : 'lg:self-stretch'}
          action={
            <button type="button" className="btn btn-quiet btn-sm" onClick={() => setGoalsOpen(true)}>
              <Icon name="target" size={13} />
              {t('Edit')}
            </button>
          }
        >
          {goalProgress === null ? (
            <p className="field-hint">{t('Set an amount to aim for and the period fills this meter.')}</p>
          ) : (
            /* The same meter the dashboard's goal tile uses. */
            <div className="relative flex flex-col gap-2">
              <GoalCheer periodFrom={range.from} reached={goalProgress.reached} />
              <div className="flex items-baseline gap-2">
                <span className="text-[2.1rem] font-bold leading-none tabular">
                  {Math.round(goalProgress.percent)}%
                </span>
                <span className="field-hint">
                  {t('of')} <Money value={goalProgress.target} />
                </span>
              </div>
              <span className="goal-bar" aria-hidden>
                <i
                  style={{
                    width: `${Math.max(1, Math.min(100, goalProgress.percent))}%`,
                    background: goalProgress.reached ? 'var(--good)' : 'var(--accent)',
                  }}
                />
              </span>
              <div className="min-w-0">
                <p className="text-[0.9rem]">
                  <Money value={summary.total_earned} className="font-bold" /> / <Money value={goalProgress.target} />
                </p>
                {goalProgress.reached ? (
                  <p className="text-[0.85rem] font-semibold text-good-read">{t('Reached')} 🎉</p>
                ) : (
                  <p className="field-hint">
                    <Money value={goalProgress.remaining} /> {t('to go')}
                    {pace !== null && !pace.ahead && (
                      <span className="block text-warn-read">
                        {t('Needs')} <Money value={pace.perDay} /> {t('a day from here')}
                      </span>
                    )}
                  </p>
                )}
                {goalProgress.note && <p className="field-hint">«{goalProgress.note}»</p>}
              </div>
            </div>
          )}
        </Panel>

        {/* Компактно, а не во весь рост: вопрос здесь один — сколько платит час сейчас и куда он идёт, — и на него… */}
          {rate.length > 1 && (
            <Panel title={t('Your hour, week by week')} hint={t('Where a raise — or a quiet cut — shows up first.')}>
              <div className="flex items-baseline justify-between gap-2">
                <FlowMoney value={Math.round(rate[rate.length - 1].value)} className="text-[1.6rem] font-bold" />
                <Delta percent={delta(rate[rate.length - 1].value, rate[rate.length - 2].value)} />
              </div>
              <Spark values={rate.map((point) => point.value)} />
              <div className="flex justify-between text-[0.66rem] font-semibold uppercase text-faint tabular">
                <span>{rate[0].label}</span>
                <span>{rate[rate.length - 1].label}</span>
              </div>
            </Panel>
          )}
        </div>
      </div>

      {/* ==== The year, square by square ==== */}
      <YearHeat days={heatDays} />

      {/* ==== Where the money came from, and when in the day ==== Каждая во всю ширину, а не парой. «Как собрались день */}
      {(waterfallSteps.length > 0 || dialTotal > 0) && (
        <div className="flex flex-col gap-4">
          {waterfallSteps.length > 0 && (
            <Panel title={t('How the money assembled')} hint={t('Every source in one bar; the cuts hang under it.')}>
              <MoneyFlow steps={waterfallSteps} />
              {(summary.tip_out > 0 || summary.deductions > 0 || summary.tax > 0) && (
                <dl className="mt-3 flex flex-col gap-1 border-t border-border pt-2 text-[0.85rem]">
                  {summary.tip_out > 0 && (
                    <div className="flex justify-between">
                      <dt className="text-muted">{t('Tip-out')}</dt>
                      <dd className="text-danger-read">−<Money value={summary.tip_out} /></dd>
                    </div>
                  )}
                  {summary.deductions > 0 && (
                    <div className="flex justify-between">
                      <dt className="text-muted">{t('Meals and fines')}</dt>
                      <dd className="text-danger-read">−<Money value={summary.deductions} /></dd>
                    </div>
                  )}
                  {/* What the fines were actually for. The total above says how
                      much; only this says whether it is worth a conversation. */}
                  {summary.deductions_by_reason.map((split) => (
                    <div key={split.reason} className="flex justify-between pl-3">
                      <dt className="text-muted text-[0.8rem]">
                        {t(REASON_LABEL[split.reason])}
                        {split.days > 1 && <span className="text-muted"> · {n(split.days, 'days')}</span>}
                      </dt>
                      <dd className="text-muted text-[0.8rem] tabular">
                        −<Money value={split.amount} />
                      </dd>
                    </div>
                  ))}
                  {summary.tax > 0 && (
                    <>
                      <div className="flex justify-between">
                        <dt className="text-muted">{t('Tax withheld')}</dt>
                        <dd className="text-danger-read">−<Money value={summary.tax} /></dd>
                      </div>
                      <div className="flex justify-between font-bold">
                        <dt>{t('Take-home')}</dt>
                        <dd><Money value={summary.net_earned} /></dd>
                      </div>
                    </>
                  )}

                  {/* Below the take-home line on purpose: this money left after the wage arrived, and folding it in would stop the… */}
                  {summary.expenses > 0 && (
                    <div className="mt-1 border-t border-border pt-1.5">
                      <div className="flex justify-between">
                        <dt className="text-muted">{t('And the work cost you')}</dt>
                        <dd className="text-muted">−<Money value={summary.expenses} /></dd>
                      </div>
                      {summary.expenses_by_kind.map((split) => (
                        <div key={split.kind} className="flex justify-between pl-3">
                          <dt className="text-muted text-[0.8rem]">{t(EXPENSE_LABEL[split.kind])}</dt>
                          <dd className="text-muted text-[0.8rem] tabular">
                            −<Money value={split.amount} />
                          </dd>
                        </div>
                      ))}
                      {summary.travel_share_of_tips !== null && (
                        <p className="field-hint mt-1">
                          {t('The taxi home ate')} {summary.travel_share_of_tips}%{' '}
                          {t('of your tips')}
                        </p>
                      )}
                    </div>
                  )}
                </dl>
              )}
            </Panel>
          )}

          {dialTotal > 0 && (
            <Panel
              title={t('Around the clock')}
              hint={t('Midnight on top; the brighter the hour, the more it brings.')}
              action={<span className="field-hint tabular">{formatMoneyCompact(settings, dialTotal)}</span>}
            >
              {/* Круг слева, доли справа — рядом, а не одно под другим. */}
              <div className="flex flex-col items-center gap-6 sm:flex-row sm:items-center">
              <span className="w-full max-w-[18rem] shrink-0">
                <ClockRing hours={dial} />
              </span>
              <div className="grid w-full grid-cols-1 gap-x-6 gap-y-3 sm:grid-cols-2">
                {dayParts.map((part) => (
                  <div key={part.label}>
                    <p className="flex items-baseline justify-between gap-1 text-[0.72rem] font-semibold">
                      <span className="text-muted">{t(part.label)}</span>
                      <span className="tabular">{Math.round((part.value / dialTotal) * 100)}%</span>
                    </p>
                    <span className="mt-1 block h-1.5 overflow-hidden rounded-full bg-surface-2">
                      <i
                        className="block h-full rounded-full"
                        style={{
                          width: `${(part.value / dialTotal) * 100}%`,
                          background: 'var(--accent)',
                          opacity: part.value === peakPart ? 1 : 0.45,
                        }}
                      />
                    </span>
                  </div>
                ))}
              </div>
              </div>
            </Panel>
          )}
        </div>
      )}

      {/* ==== The seven days: one card, three questions ==== */}
      {weekRows.length > 0 && (
        <Panel
          title={t('Weekdays')}
          flush
          action={
            <Segmented
              value={weekMode}
              options={WEEK_MODES.map((mode) => ({ value: mode.id, label: t(mode.label) }))}
              onChange={setWeekMode}
            />
          }
        >
          <div className="overflow-x-auto">
            <table className="w-full text-[0.9rem]">
              <thead>
                <tr className="border-b border-border bg-surface-2/40 text-left">
                  <th className={TH}>{t('Weekday')}</th>
                  <th className={TH}>{t('Distribution')}</th>
                  <th className={`${TH} text-right`}>{t('Total')}</th>
                </tr>
              </thead>
              <tbody>
                {weekRows.map((row) => {
                  const value = weekMode === 'money' ? row.money : weekMode === 'hours' ? row.hours : row.rate;

                  return (
                    <tr key={row.weekday} className="border-t border-border">
                      <td className="px-4 py-2.5">
                        <span className="font-semibold">{weekdayName(row.weekday)}</span>
                        {/* Что осталось от «Формы вашей недели»: когда день обычно начинается и кончается и сколько раз он случился. */}
                        {/* На телефоне этой подписи нет: вместе с ней колонка
                            «Итого» уезжала за правый край таблицы. */}
                        {row.from !== null && row.to !== null && (
                          <span className="ml-2 hidden whitespace-nowrap text-[0.74rem] text-faint tabular sm:inline">
                            {clockAt(row.from)}–{clockAt(row.to)} ×{row.count}
                          </span>
                        )}
                      </td>
                      <td className="px-4 py-2.5">
                        <span className="block h-2 w-24 overflow-hidden rounded-full bg-surface-2 sm:w-32 md:w-48">
                          <i
                            className="block h-full rounded-full"
                            style={{
                              width: `${Math.max(2, Math.min(100, (value / weekPeak) * 100))}%`,
                              background: 'var(--accent)',
                              opacity: value === weekPeak ? 1 : 0.5,
                            }}
                          />
                        </span>
                      </td>
                      <td className="px-4 py-2.5 text-right font-bold tabular">
                        {weekMode === 'money' ? (
                          <Money value={row.money} />
                        ) : weekMode === 'hours' ? (
                          <>
                            {hrs(row.hours)} {t('h')}
                          </>
                        ) : row.hours >= 1 ? (
                          <>
                            <Money value={row.rate} />/{t('h')}
                          </>
                        ) : (
                          <span className="text-faint">—</span>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </Panel>
      )}

      {/* ==== Twelve months, and what an hour of them paid ==== */}
      {(months.length > 0 || topShifts.length > 0) && (
        <div
          className={`grid items-start gap-4 ${
            months.length > 0 && topShifts.length > 0 ? 'lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]' : ''
          }`}
        >
          {months.length > 0 && (
            <Panel
              title={t('Twelve months')}
              hint={
                months.some((month) => month.missing)
                  ? t('Some months could not be loaded. Open the page again to fill them in.')
                  : t('Is this month normal?')
              }
              flush
              action={
                <span className="flex flex-wrap items-center gap-x-3 gap-y-1 text-[0.72rem] font-semibold text-muted">
                  {([['Shifts', 'var(--s1)'], ['Sales', 'var(--s2)'], ['Tips', 'var(--s3)']] as const).map(
                    ([label, colour]) => (
                      <span key={label} className="flex items-center gap-1.5">
                        <span className="h-2 w-2 rounded-full" style={{ background: colour }} />
                        {t(label)}
                      </span>
                    ),
                  )}
                </span>
              }
            >
              <div className="overflow-x-auto">
                <table className="w-full text-[0.9rem]">
                  <thead>
                    <tr className="border-b border-border bg-surface-2/40 text-left">
                      <th className={TH}>{t('Month')}</th>
                      <th className={TH}>{t('Distribution')}</th>
                      <th className={`${TH} text-right`}>{t('Amount')}</th>
                    </tr>
                  </thead>
                  {/* Месяц без записей не рисуется вовсе. */}
                  <tbody>
                    {months.map((month) => (
                      <tr
                        key={month.label}
                        className={`border-t border-border ${month.current ? 'bg-surface-2/40' : ''}`}
                      >
                        <td className="px-4 py-2 font-semibold capitalize">{month.label}</td>
                        <td className="px-4 py-2">
                          {month.missing ? (
                            <span className="field-hint" data-testid="month-missing">{t('Not loaded')}</span>
                          ) : (
                          /* Во всю ширину колонки: полоса в десять рем внутри колонки в сорок читалась как обрубок. */
                          <span className="block h-2.5 w-full overflow-hidden rounded-full bg-surface-2">
                            <span
                              className="flex h-full overflow-hidden rounded-full"
                              style={{
                                width: `${Math.max(2, Math.min(100, (month.earned / monthPeak) * 100))}%`,
                                opacity: month.current ? 1 : 0.72,
                              }}
                            >
                              {month.parts === null ? (
                                <i className="block h-full w-full" style={{ background: 'var(--accent)' }} />
                              ) : (
                                <>
                                  <i style={{ width: `${month.parts.shifts}%`, background: 'var(--s1)' }} />
                                  <i style={{ width: `${month.parts.sales}%`, background: 'var(--s2)' }} />
                                  <i style={{ width: `${month.parts.tips}%`, background: 'var(--s3)' }} />
                                </>
                              )}
                            </span>
                          </span>
                          )}
                        </td>
                        <td className={`px-4 py-2 text-right tabular ${month.current ? 'font-bold' : 'text-muted'}`}>
                          {month.missing ? '—' : <Money value={month.earned} />}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </Panel>
          )}

        </div>
      )}

      {/* ==== Что стоит дозаполнить и как спали между сменами ==== Каждая во всю ширину, а не двумя колонками. «Дозапол */}
      <RecordsHealthCard />

      <RhythmCard />

      {/* ==== Mix, shifts, raises, currencies ==== */}
      <div className="cards">

        {/* Раньше эта карточка держала две разбивки — по дням недели и по сменам. */}
        {topShifts.length > 0 && (
          /* Таблицей, а не полосами. */
          <Panel
            title={t('What feeds the month')}
            hint={t('Which shift brings the money, and what an hour of it is worth.')}
            flush
          >
            <div className="overflow-x-auto">
              <table className="w-full text-[0.9rem]">
                <thead>
                  <tr className="border-b border-border bg-surface-2/40 text-left">
                    <th className={TH}>{t('Shift')}</th>
                    <th className={`${TH} text-right`}>{t('Hours')}</th>
                    <th className={`${TH} text-right`}>{t('Amount')}</th>
                    <th className={`${TH} text-right`}>{t('Per hour')}</th>
                  </tr>
                </thead>
                <tbody>
                  {topShifts.map((row, index) => (
                    <tr key={row.name} className="border-t border-border">
                      <td className="px-4 py-2 font-semibold">
                        <span className="flex items-center gap-2">
                          <span
                            className="h-2 w-2 shrink-0 rounded-full"
                            style={{ background: `var(--s${(index % 5) + 1})` }}
                          />
                          {row.name}
                        </span>
                      </td>
                      <td className="px-4 py-2 text-right tabular text-muted">{hrs(row.hours)}</td>
                      <td className="px-4 py-2 text-right tabular">
                        <Money value={row.value} />
                      </td>
                      {/* Час считается только там, где отработан хотя бы один:
                          две минуты делятся в ставку в тысячах. */}
                      <td className="px-4 py-2 text-right font-bold tabular">
                        {row.hours >= 1 ? <Money value={row.value / row.hours} /> : '—'}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </Panel>
        )}

        {summary.raises.length > 0 && (
          <Panel
            title={t('When the rate moved')}
            hint={t('Read out of the shifts themselves, so it is money that actually changed hands.')}
          >
            {/* The headline is the part nobody can name off the top of their
                head and everybody feels: how long it has been. */}
            <p className="text-[1.6rem] font-extrabold tracking-tight">
              {n(Math.round(summary.raises[0].days_ago / 30), 'months')}
            </p>
            <p className="field-hint">{t('since the last change')}</p>

            <ul className="mt-2.5 flex flex-col gap-1.5">
              {summary.raises.slice(0, 6).map((raise) => (
                <li
                  key={`${raise.shift_id}-${raise.on}`}
                  className="flex flex-wrap items-baseline gap-x-2 border-t border-border pt-1.5 text-[0.85rem]"
                >
                  <span className="tabular text-muted">{raise.on}</span>
                  <span className="min-w-0 flex-1 truncate">
                    {raise.location_name ?? raise.shift_name}
                  </span>
                  <span className="tabular">
                    <Money value={raise.before} /> → <Money value={raise.after} />
                    <span className="text-muted">{t(PERIOD_SUFFIX[raise.period])}</span>
                  </span>
                  <span
                    className={`tabular w-full text-right text-[0.78rem] ${
                      raise.worth_since < 0 ? 'text-danger-read' : 'text-good-read'
                    }`}
                  >
                    {raise.worth_since < 0 ? '−' : '+'}
                    <Money value={Math.abs(raise.worth_since)} /> {t('since then')}
                  </span>
                </li>
              ))}
            </ul>
          </Panel>
        )}

        {summary.conversion !== null && (
          <Panel
            title={t('All of it in one currency')}
            hint={t('At the National Bank’s published rate, so you can check it against your own.')}
          >
            <p className="text-[1.6rem] font-extrabold tracking-tight text-good-read">
              ≈ {formatWith(summary.conversion.base_currency, summary.conversion.total_earned)}
            </p>
            {summary.conversion.net_earned !== summary.conversion.total_earned && (
              <p className="field-hint">
                {t('On hand')} ≈ {formatWith(summary.conversion.base_currency, summary.conversion.net_earned)}
              </p>
            )}

            <ul className="mt-2.5 flex flex-col gap-1">
              {summary.conversion.by_location.map((place) => (
                <li
                  key={place.location_id}
                  className="flex items-baseline justify-between gap-2 text-[0.86rem]"
                >
                  <span className="text-muted">
                    {placeName(place, t('No place set'))}
                    <span className="ml-1.5 text-faint">{place.currency}</span>
                  </span>
                  <span className="tabular">
                    {formatWith(place.currency, place.earned)}
                    {place.currency !== summary.conversion!.base_currency && (
                      <span className="ml-1.5 font-bold">
                        {place.converted === null
                          ? `→ ${t('no rate')}`
                          : `≈ ${formatWith(summary.conversion!.base_currency, place.converted)}`}
                      </span>
                    )}
                  </span>
                </li>
              ))}
            </ul>

            <ul className="field-hint mt-2.5 flex flex-col gap-0.5 tabular">
              {/* A range over several months is converted month by month, one rate a month. */}
              {summary.conversion.rates.map((rate) => (
                <li key={`${rate.code}-${rate.on}`}>
                  1 {rate.code} = {rate.rate} UAH · {t('official')} {rate.on}
                  {/* The rate somebody is actually handed, named as such. */}
                  {rate.market !== null && (
                    <span className="ml-2 text-muted">
                      · {t('a bank buys at')} {rate.market}
                      {rate.market_on !== null && ` · ${rate.market_on}`}
                    </span>
                  )}
                </li>
              ))}
            </ul>

            {summary.conversion.unconverted.length > 0 && (
              <p className="mt-1 text-[0.82rem] text-warn-read">
                {t('No rate for')} {summary.conversion.unconverted.join(', ')} —{' '}
                {t('that money is not in the total above.')}
              </p>
            )}
          </Panel>
        )}
      </div>

      {/* ==== Cities and the shelf ==== */}
      <div className="cards">
        <CitiesCard />

        <TrophyShelf />
      </div>

      {/* ==== Мелкие факты плотной лентой ==== */}
      <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
        {summary.premium_earned > 0 && (
          <Fact label={t('Premiums')} icon="spark">
            <p className="tile-value text-good-read">
              +<Money value={summary.premium_earned} />
            </p>
            <p className="field-hint">
              {summary.night_hours > 0
                ? `${hrs(summary.night_hours)} ${t('night hours and public holidays')}`
                : t('public holidays')}
            </p>
          </Fact>
        )}

        {summary.overtime_hours > 0 && (
          <Fact label={t('Overtime')} icon="flame">
            <p className="tile-value">
              +<Money value={summary.overtime_earned} />
            </p>
            <p className="field-hint">
              {hrs(summary.overtime_hours)} {t('hours past the weekly threshold')}
            </p>
          </Fact>
        )}

        {summary.revenue_earned > 0 && (
          <Fact label={t('Percentage')} icon="chart">
            <p className="tile-value text-good-read">
              +<Money value={summary.revenue_earned} />
            </p>
            <p className="field-hint">
              {t('from takings of')} <Money value={summary.revenue_counted} />
            </p>
          </Fact>
        )}

        {bestDay !== null && (
          <Fact label={t('Best day')} icon="trophy">
            <p className="tile-value text-good-read">
              <Money value={bestDay.earned} />
            </p>
            <p className="field-hint">
              {sentenceCase(
                new Intl.DateTimeFormat(lang, { weekday: 'long', day: 'numeric', month: 'long' }).format(
                  new Date(`${bestDay.date}T00:00:00`),
                ),
                lang,
              )}
            </p>
          </Fact>
        )}

        {tipsSplit !== null && (
          <Fact label={t('Tips: cash against card')}>
            <div className="mb-1.5 mt-1 flex h-2.5 gap-[2px] overflow-hidden rounded-full">
              <span style={{ width: `${tipsSplit.cashShare}%`, background: 'var(--s3)' }} title={t('Cash')} />
              <span style={{ width: `${100 - tipsSplit.cashShare}%`, background: 'var(--s1)' }} title={t('Card')} />
            </div>
            <p className="flex flex-wrap gap-x-3 text-[0.85rem]">
              <span>
                <span className="mr-1 inline-block h-2 w-2 rounded-full" style={{ background: 'var(--s3)' }} />
                {t('Cash')} <Money value={tipsSplit.cash} className="font-semibold" />
              </span>
              <span>
                <span className="mr-1 inline-block h-2 w-2 rounded-full" style={{ background: 'var(--s1)' }} />
                {t('Card')} <Money value={tipsSplit.card} className="font-semibold" />
              </span>
            </p>
          </Fact>
        )}
      </div>

      {/* ==== Places ==== */}
      {comparison !== null && (
        <Panel
          title={t('Places side by side')}
          flush
          hint={t(
            anyCommute
              ? 'Which hour is worth more once the journey counts — the question behind holding two jobs.'
              : 'Which hour is worth more — the question behind holding two jobs.',
          )}
        >
          <div className="overflow-x-auto">
            <table className="w-full text-[0.85rem]">
              <thead>
                <tr className="border-b border-border bg-surface-2/40 text-left">
                  {[t('Place of work'), t('Days worked'), t('Hours'), t('Earned'), t('Tips'), t('Per hour')].map((column) => (
                    <th key={column} className={TH}>
                      {column}
                    </th>
                  ))}
                  {/* Only where somebody has actually said how far a place is.
                      An empty column would read as "the journey is nothing". */}
                  {anyCommute && <th className={TH}>{t('Per hour with travel')}</th>}
                </tr>
              </thead>
              <tbody>
                {[...comparison]
                  .sort((a, b) => b.per_hour - a.per_hour)
                  .map((place) => (
                    <tr key={place.location_id} className="border-t border-border">
                      <td className="px-4 py-2">
                        <span className="mr-1.5 inline-block h-2 w-2 rounded-full" style={{ background: place.colour }} />
                        {placeName(place, t('No place set'))}
                        {place.days_worked > 0 && place.days_worked < 3 && (
                          <span className="chip ml-1.5 chip-warn">{t('few shifts')}</span>
                        )}
                      </td>
                      <td className="px-4 py-2 tabular">{place.days_worked}</td>
                      <td className="px-4 py-2 tabular">{hrs(place.hours)}</td>
                      {/* Where the range mixes currencies, each place is labelled with its own: printing zloty with a hryvnia mark… */}
                      {summary.currencies.length > 1 ? (
                        <>
                          <td className="px-4 py-2 tabular">{formatWith(currencyOf(place), place.earned)}</td>
                          <td className="px-4 py-2 tabular">{formatWith(currencyOf(place), place.tips)}</td>
                          <td className="px-4 py-2 font-semibold tabular">{formatWith(currencyOf(place), place.per_hour)}</td>
                        </>
                      ) : (
                        <>
                          <td className="px-4 py-2"><Money value={place.earned} /></td>
                          <td className="px-4 py-2"><Money value={place.tips} /></td>
                          <td className="px-4 py-2 font-semibold"><Money value={place.per_hour} /></td>
                        </>
                      )}
                      {anyCommute && (
                        <td className="px-4 py-2 tabular">
                          {place.commute == null ? (
                            <span className="text-muted">—</span>
                          ) : summary.currencies.length > 1 ? (
                            formatWith(currencyOf(place), place.commute.per_hour_with_travel)
                          ) : (
                            <Money value={place.commute.per_hour_with_travel} />
                          )}
                        </td>
                      )}
                    </tr>
                  ))}
              </tbody>
            </table>
          </div>
        </Panel>
      )}

      </div>
      )}

      <GoalsModal open={goalsOpen} onClose={() => setGoalsOpen(false)} onSaved={loadGoals} />
    </div>
  );
}

/** The page's shape while the period is on its way: the band of figures and the two cards under it. */
function StatsLoading() {
  return (
    <div aria-busy="true" className="flex flex-col gap-4" data-testid="stats-loading">
      <div className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-6">
        {Array.from({ length: 6 }, (_, index) => (
          <Skeleton key={index} height="6.5rem" />
        ))}
      </div>
      <div className="grid gap-4 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <Skeleton height="18rem" />
        <SkeletonRows rows={2} height="8.5rem" />
      </div>
    </div>
  );
}

/** One figure in the band at the top of the page. */
function Tile({
  label,
  icon,
  delta: change,
  hero = false,
  fit,
  children,
}: {
  label: string;
  icon: string;
  delta: number | null;
  hero?: boolean;
  /** The figure as it will read, so a long one is set smaller rather than cut off. */
  fit?: string;
  children: React.ReactNode;
}) {
  // A tile on a phone is some 140 px wide inside, which holds about eleven
  // figures at the usual size: a month near the top of what the server takes
  // («₴3 100 000 000») was cut off mid-number. The tile measures itself and
  // the figure is set no larger than fits; a short one keeps the usual size.
  const sized =
    fit === undefined
      ? undefined
      : ({ ['--tile-value-size' as string]: `min(1.35rem, calc(100cqi / ${(fit.length * 0.64).toFixed(2)}))` } as React.CSSProperties);

  return (
    <div
      className={`tile reveal lift glow ${hero ? 'tile--hero' : ''} ${fit === undefined ? '' : '[container-type:inline-size]'}`}
      style={sized}
    >
      <span className="tile-label !gap-2 justify-between">
        <span className="truncate">{label}</span>
        <Icon name={icon} size={15} className={hero ? '' : 'text-(--accent)'} />
      </span>
      <span className="flex flex-wrap items-baseline gap-2">
        {children}
        {/* На залитой плитке зелёная и красная дельта тонут в акценте, поэтому
            там это чип на просвет: знак и цифра, цветом фона. */}
        {hero
          ? change !== null && (
              <span
                className="rounded px-1.5 py-0.5 text-[0.66rem] font-bold tabular"
                style={{ background: 'color-mix(in srgb, var(--accent-ink) 22%, transparent)' }}
              >
                {change > 0 ? '+' : change < 0 ? '−' : ''}
                {Math.abs(Math.round(change))}%
              </span>
            )
          : <Delta percent={change} />}
      </span>
    </div>
  );
}

/** One small true thing, for the dense ribbon the page finishes on. */
function Fact({ label, icon, children }: { label: string; icon?: string; children: React.ReactNode }) {
  return (
    <div className="card reveal lift flex items-start justify-between gap-2 p-3.5">
      <div className="min-w-0">
        <span className="tile-label">{label}</span>
        {children}
      </div>
      {icon !== undefined && <Icon name={icon} size={20} className="mt-0.5 text-(--accent) opacity-45" />}
    </div>
  );
}

/** A line the size of a finger: enough to show which way the hourly rate is drifting, and nothing else. */
function Spark({ values }: { values: number[] }) {
  const W = 220;
  const H = 64;
  const low = Math.min(...values);
  const high = Math.max(...values);
  // Flat weeks would divide by nothing and draw the line off the top edge.
  const span = high - low || 1;
  const x = (index: number) => (values.length === 1 ? W / 2 : (W * index) / (values.length - 1));
  const y = (value: number) => 6 + (H - 12) * (1 - (value - low) / span);
  const path = values.map((value, index) => `${index === 0 ? 'M' : 'L'} ${x(index)} ${y(value)}`).join(' ');

  // `h-16 w-full` рисовало линию в 220 точек по центру трёхсотпиксельной карточки: viewBox вписывается по меньшей…
  return (
    <svg viewBox={`0 0 ${W} ${H}`} className="my-2 block aspect-[220/64] w-full" aria-hidden="true">
      <path
        d={path}
        fill="none"
        stroke="var(--accent)"
        strokeWidth="2.5"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <circle cx={x(values.length - 1)} cy={y(values[values.length - 1])} r="4" fill="var(--accent)" />
    </svg>
  );
}

/** The shower for the moment the meter fills — once per period, remembered locally: the tenth visit to a taken… */
function GoalCheer({ periodFrom, reached }: { periodFrom: string; reached: boolean }) {
  const [burst, setBurst] = useState(false);

  useEffect(() => {
    if (!reached) return;

    const key = `shifter.cheer.${periodFrom}`;

    if (window.localStorage.getItem(key) !== null) return;

    window.localStorage.setItem(key, '1');
    setBurst(true);
  }, [periodFrom, reached]);

  return burst ? <ConfettiBurst /> : null;
}
