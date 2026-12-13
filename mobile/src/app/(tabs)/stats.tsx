import { Ionicons } from '@expo/vector-icons';
import { useRouter } from 'expo-router';
import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  RefreshControl,
  ScrollView,
  StyleSheet,
  Text,
  useColorScheme,
  View,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Gesture, GestureDetector } from 'react-native-gesture-handler';

import { ClockRing, MoneyFlow, MonthBars } from '@/components/charts';
import { SkiaEarnedChart } from '@/components/skia-earned-chart';
import { WeekStoryCard } from '@/components/week-story';
import { GoalCard } from '@/components/goal-card';
import { Appear, Press, Roll } from '@/components/motion';
import { RhythmCard } from '@/components/rhythm-card';
import { CitiesCard } from '@/components/cities-card';
import { RecordsHealthCard } from '@/components/records-health';
import { WeatherEffectCard } from '@/components/weather-effect';
import { YearHeatCard } from '@/components/year-heat';
import { TrophyShelf } from '@/components/trophy-shelf';
import { Weekdays } from '@/components/weekdays';
import { byWeekday } from '@/lib/rhythm';

import { Colors, Palette, FontSize } from '@/constants/theme';
import { api } from '@/lib/api';
import type * as Wire from '@/lib/api-schema';
import {
  addMonths,
  changeOf,
  currentMonth,
  monthBounds,
  monthLabel,
  previousRange,
  todayKey,
} from '@/lib/calendar';
import { earnedBefore as earnedAtRatesNow } from '@/lib/earned-before';
import { DaysResponse, money, moneyIn, plural } from '@/lib/types';
import { t, tf } from '@/lib/i18n';
import { buzz } from '@/lib/haptics';

/** Money and hours at one place, and what the journey does to them. */
interface PlaceTotal
  extends Pick<
    Wire.LocationTotalDto,
    'location_id' | 'name' | 'colour' | 'hours' | 'earned' | 'days_worked' | 'tips' | 'per_hour' | 'currency'
  > {
  /** Null where nobody has said how far the place is. */
  commute: Pick<Wire.CommuteDto, 'travel_hours' | 'fares' | 'per_hour_with_travel'> | null;
}

/**
 * DaysDto, as far as the stats read it. currencies is every currency the range
 * touches: more than one means ₴ is a lie. revenue_earned is the share of the
 * takings, already inside shifts_earned.
 */
interface Summary
  extends DaysResponse,
    Pick<
      Wire.DaysDto,
      | 'currencies'
      | 'sales_earned'
      | 'period_earned'
      | 'overtime_earned'
      | 'premium_earned'
      | 'shifts_earned'
      | 'revenue_earned'
      | 'revenue_counted'
    > {
  by_location: PlaceTotal[];
}

type Span = 'month' | 'year';

/** Statistics in the hand: the four numbers people actually quote, then the shape of the money and the shape of… */
export default function StatsScreen() {
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const insets = useSafeAreaInsets();
  const router = useRouter();
  const styles = makeStyles(palette);

  const [span, setSpan] = useState<Span>('month');
  const [month, setMonth] = useState(currentMonth());
  const [summary, setSummary] = useState<Summary | null>(null);
  const [before, setBefore] = useState<Summary | null>(null);
  const [partial, setPartial] = useState(false);
  const [months, setMonths] = useState<{ label: string; value: number; current: boolean }[]>([]);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);

  /** A place's hourly rate in the currency it is actually paid in. */
  const rate = (place: { currency: string }, value: number) =>
    (summary?.currencies ?? []).length > 1
      ? moneyIn(place.currency === '' ? (summary?.conversion?.base_currency ?? 'UAH') : place.currency, value)
      : money(value);

  /** An amount in the currency the totals are actually in. */
  const amount = (value: number) =>
    (summary?.currencies ?? []).length > 1
      ? moneyIn(summary?.conversion?.base_currency ?? 'UAH', value)
      : money(value);

  const bounds =
    span === 'month'
      ? monthBounds(month)
      : { from: `${month.year}-01-01`, to: `${month.year}-12-31` };

  const load = useCallback(async () => {
    const past = previousRange(span, month, todayKey());

    try {
      // The base is asked for here alone: this is the screen where a period
      // is meant to read as one number, and that is what a conversion is for.
      const [now, then] = await Promise.all([
        api<Summary>(`/shifter/v1/days?from=${bounds.from}&to=${bounds.to}&base=UAH`),
        api<Summary>(
          `/shifter/v1/days?from=${past.range.from}&to=${past.range.to}&base=UAH`,
        ).catch(() => null),
      ]);

      setSummary(now);
      setBefore(then);
      setPartial(past.partial);
      setError(null);
    } catch {
      setError(t('Не дотянулись до сервера.'));
    }
  }, [bounds.from, bounds.to, span, month]);

  useEffect(() => {
    void load();
  }, [load]);

  // Twelve months back, one request each — the same call the site makes.
  useEffect(() => {
    let cancelled = false;

    void (async () => {
      const now = currentMonth();
      const rows: { label: string; value: number; current: boolean }[] = [];

      for (let back = 11; back >= 0; back--) {
        const at = addMonths(now, -back);
        const range = monthBounds(at);

        try {
          const data = await api<DaysResponse>(`/shifter/v1/days?from=${range.from}&to=${range.to}`);

          rows.push({
            label: monthLabel(at).slice(0, 3),
            value: data.total_earned,
            current: back === 0,
          });
        } catch {
          rows.push({ label: monthLabel(at).slice(0, 3), value: 0, current: back === 0 });
        }
      }

      if (!cancelled) setMonths(rows);
    })();

    return () => {
      cancelled = true;
    };
  }, []);

  // Which hours of the day this person is actually on shift.
  const dial = useMemo(() => {
    const hours = new Array(24).fill(0) as number[];

    for (const day of summary?.days ?? []) {
      for (const shift of day.shifts) {
        if (!shift.worked) continue;

        const start = Number(shift.start_time.slice(0, 2));
        const end = Number(shift.end_time.slice(0, 2));

        // How many hours the shift spans, wrapping midnight.
        const span = end === start ? 1 : (end - start + 24) % 24;

        for (let step = 0; step < span; step++) hours[(start + step) % 24] += 1;
      }
    }

    return hours;
  }, [summary]);

  const parts = summary === null
    ? []
    : [
        // The percentage comes out of the shifts figure it already sits inside: hidden there it cannot be seen to be…
        { name: t('Смены'), value: summary.shifts_earned - summary.revenue_earned, colour: palette.accent },
        { name: t('Процент'), value: summary.revenue_earned, colour: '#B5449C' },
        { name: t('Надбавки'), value: summary.premium_earned + summary.overtime_earned, colour: palette.good },
        { name: t('Продажи'), value: summary.sales_earned, colour: '#D97706' },
        { name: t('Чаевые'), value: summary.tips_earned, colour: '#0891B2' },
      ].filter((part) => part.value > 0);

  // Converted where the range mixes currencies: adding złoty to hryvnia and dividing by hours is a number with no…
  const perHour =
    summary === null || summary.hours < 1
      ? null
      : (summary.conversion?.total_earned ?? summary.total_earned) / summary.hours;

  // The same period a year or a month back, cut to the same length where this one is still running, and
  // converted at this period's rates, so the change is the work rather than the hryvnia moving in between.
  const earnedBefore = before === null || summary === null ? null : earnedAtRatesNow(before, summary);
  const perHourBefore =
    earnedBefore === null || before === null || before.hours < 1 ? null : earnedBefore / before.hours;

  const step = (by: number) => {
    setSummary(null);
    setBefore(null);
    setMonth((at) => (span === 'month' ? addMonths(at, by) : { ...at, year: at.year + by }));
  };

  // Sideways changes the period, the way it does on the calendar.
  const swipe = Gesture.Pan()
    .activeOffsetX([-24, 24])
    .failOffsetY([-16, 16])
    .onEnd((event) => {
      if (Math.abs(event.translationX) < 60) return;

      step(event.translationX < 0 ? 1 : -1);
    })
    .runOnJS(true);

  return (
    <GestureDetector gesture={swipe}>
    <ScrollView
      style={styles.screen}
      contentContainerStyle={[styles.content, { paddingTop: insets.top + 10 }]}
      refreshControl={
        <RefreshControl
          refreshing={refreshing}
          onRefresh={() => {
            setRefreshing(true);
            void load().finally(() => setRefreshing(false));
          }}
        />
      }
    >
      <View style={styles.titleRow}>
        <Text style={styles.title}>{t('Статистика')}</Text>
        <Press hitSlop={10} onPress={() => router.push('/compare')}>
          <Text style={styles.compareLink}>{t('месяц против месяца →')}</Text>
        </Press>
      </View>

      <View style={styles.toolbar}>
        {(['month', 'year'] as Span[]).map((value) => (
          <Press
            selected={span === value}
            key={value}
            style={[styles.segment, span === value && styles.segmentOn]}
            onPress={() => {
              buzz.choose();
              setSpan(value);
            }}
          >
            <Text style={[styles.segmentText, span === value && styles.segmentTextOn]}>
              {value === 'month' ? t('Месяц') : t('Год')}
            </Text>
          </Press>
        ))}
        <View style={styles.spacer} />
        <Press
          style={styles.navButton}
          onPress={() => step(-1)}
          accessibilityLabel={span === 'month' ? t('Предыдущий месяц') : t('Предыдущий год')}
        >
          <Text style={styles.navText}>‹</Text>
        </Press>
        <Text style={styles.period}>
          {span === 'month' ? monthLabel(month) : `${month.year}`}
        </Text>
        <Press
          style={styles.navButton}
          onPress={() => step(1)}
          accessibilityLabel={span === 'month' ? t('Следующий месяц') : t('Следующий год')}
        >
          <Text style={styles.navText}>›</Text>
        </Press>
      </View>

      {error !== null && <Text style={styles.error}>{error}</Text>}

      <Appear>
      <View style={styles.kpis}>
        {/* Where the range mixes currencies the plain sum is hryvnia and zloty added together as if they were the same… */}
        <Kpi
          palette={palette}
          label={t("Заработано")}
          value={
            summary?.conversion != null
              ? `≈ ${moneyIn(summary.conversion.base_currency, summary.conversion.total_earned)}`
              : money(summary?.total_earned ?? 0)
          }
          change={changeOf(
            summary?.conversion?.total_earned ?? summary?.total_earned ?? 0,
            earnedBefore ?? 0,
          )}
          sign={summary?.conversion?.total_earned ?? summary?.total_earned ?? 0}
          strong
        />
        {/* Every other figure on this screen is guarded; this one stamped a hryvnia sign on a sum of hryvnia and złoty… */}
        <Kpi
          palette={palette}
          label={t("В час")}
          value={
            perHour === null
              ? '—'
              : (summary?.currencies ?? []).length > 1
                ? moneyIn(summary?.conversion?.base_currency ?? 'UAH', perHour)
                : money(perHour)
          }
          change={perHour === null || perHourBefore === null ? null : changeOf(perHour, perHourBefore)}
        />
        <Kpi
          palette={palette}
          label={t("Смен")}
          amount={summary?.days_worked ?? 0}
          change={changeOf(summary?.days_worked ?? 0, before?.days_worked ?? 0)}
        />
        <Kpi
          palette={palette}
          label={t("Часов")}
          amount={Math.round(summary?.hours ?? 0)}
          change={changeOf(summary?.hours ?? 0, before?.hours ?? 0)}
        />
      </View>
      </Appear>

      {/* The comparison as a shape rather than a percentage: whether the month started slowly and caught up, or… */}
      {summary !== null && summary.days.some((day) => day.earned > 0) && (
        <Appear index={1}>
          <View style={styles.card}>
            <Text style={styles.cardTitle}>
              {span === 'month' ? t('Темп месяца') : t('Темп года')}
            </Text>
            <SkiaEarnedChart
              palette={palette}
              days={summary.days}
              from={bounds.from}
              to={bounds.to}
              today={todayKey()}
              ghost={
                before !== null
                  ? { days: before.days, ...previousRange(span, month, todayKey()).range }
                  : null
              }
              format={amount}
            />
          </View>
        </Appear>
      )}

      <GoalCard
        palette={palette}
        earned={summary?.total_earned ?? 0}
        visible={span === 'month' && summary !== null}
        from={bounds.from}
        to={bounds.to}
      />

      {before !== null && earnedBefore !== null && earnedBefore > 0 && (
        <Text style={styles.against}>
          {partial
            ? `${t('Против тех же дней')} ${span === 'month' ? t('прошлого месяца') : t('прошлого года')}: ${amount(earnedBefore)}`
            : `${span === 'month' ? t('Прошлый месяц') : t('Прошлый год')}: ${amount(earnedBefore)}`}
        </Text>
      )}

      {summary !== null && (
        <Appear index={2}>
          <View style={styles.card}>
            <Text style={styles.cardTitle}>{t('Чем платит каждый день недели')}</Text>
            <Weekdays rows={byWeekday(summary.days)} palette={palette} />
          </View>
        </Appear>
      )}

      {/* Which hour is worth more — the question behind holding two jobs. */}
      {(summary?.by_location ?? []).length >= 2 && (
        <View style={styles.card}>
          <Text style={styles.cardTitle}>{t('Места бок о бок')}</Text>

          {[...(summary?.by_location ?? [])]
            .sort(
              (a, b) =>
                (b.commute?.per_hour_with_travel ?? b.per_hour) -
                (a.commute?.per_hour_with_travel ?? a.per_hour),
            )
            .map((place) => (
              <View key={place.location_id} style={styles.placeRow}>
                <View style={[styles.placeDot, { backgroundColor: place.colour }]} />
                <View style={styles.grow}>
                  <Text style={styles.placeName} numberOfLines={1}>
                    {place.location_id === 0 ? t('Без места') : place.name}
                  </Text>
                  <Text style={styles.placeMeta}>
                    {plural(place.days_worked, t('смена'), t('смены'), t('смен'))} ·{' '}
                    {Math.round(place.hours)} {t('ч')}
                    {place.commute !== null &&
                      ` · +${Math.round(place.commute.travel_hours)} ${t('ч в пути')}`}
                  </Text>
                </View>
                <View style={styles.placeMoney}>
                  {/* The commute figure leads where there is one: it is the
                      number that decides which job to keep. */}
                  <Text style={styles.placeHour}>
                    {rate(place, place.commute?.per_hour_with_travel ?? place.per_hour)}
                    <Text style={styles.placeHourUnit}>{t('/час')}</Text>
                  </Text>
                  {place.commute !== null && (
                    <Text style={styles.placeWas}>
                      {tf('без дороги {rate}', { rate: rate(place, place.per_hour) })}
                    </Text>
                  )}
                </View>
              </View>
            ))}
        </View>
      )}

      {summary?.conversion != null && (
        <View style={styles.card}>
          <Text style={styles.cardTitle}>{t('Всё в одной валюте')}</Text>
          <Text style={styles.convertedTotal}>
            ≈ {moneyIn(summary.conversion.base_currency, summary.conversion.total_earned)}
          </Text>

          {summary.conversion.by_location.map((place) => (
            <View key={place.location_id} style={styles.convertRow}>
              <Text style={styles.convertPlace} numberOfLines={1}>
                {place.location_id === 0 ? t('Без места') : place.name}
                <Text style={styles.convertCode}> {place.currency}</Text>
              </Text>
              <Text style={styles.convertValue}>
                {moneyIn(place.currency, place.earned)}
                {place.currency !== summary.conversion!.base_currency && (
                  <Text style={styles.convertStrong}>
                    {place.converted === null
                      ? t('  → курса нет')
                      : `  ≈ ${moneyIn(summary.conversion!.base_currency, place.converted)}`}
                  </Text>
                )}
              </Text>
            </View>
          ))}

          {/* The rate is part of the answer: a converted wage nobody can check against their own bank is one they will act… */}
          <Text style={styles.convertRate}>
            {summary.conversion.rates
              .map((rate) => `1 ${rate.code} = ${rate.rate} UAH · ${rate.on}`)
              .join('   ')}
          </Text>

          {summary.conversion.unconverted.length > 0 && (
            <Text style={styles.convertMissing}>
              {tf('Курса нет для {codes} — эти деньги не в сумме выше.', {
                codes: summary.conversion.unconverted.join(', '),
              })}
            </Text>
          )}
        </View>
      )}

      {parts.length > 0 && (
        <View style={styles.card}>
          <Text style={styles.cardTitle}>{t('Откуда пришли деньги')}</Text>
          <MoneyFlow parts={parts} palette={palette} format={amount} />
        </View>
      )}

      {dial.some((value) => value > 0) && (
        <View style={styles.card}>
          <Text style={styles.cardTitle}>{t('Круглые сутки')}</Text>
          <ClockRing hours={dial} palette={palette} />
        </View>
      )}

      {months.length > 0 && (
        <View style={styles.card}>
          <Text style={styles.cardTitle}>{t('Двенадцать месяцев')}</Text>
          <MonthBars rows={months} palette={palette} format={amount} />
        </View>
      )}

      <RhythmCard palette={palette} />

      <Press style={styles.reportDoor} onPress={() => router.push('/report')}>
        <Ionicons name="reader-outline" size={18} color={palette.accent} />
        <Text style={styles.reportDoorText}>{t('Отчёт за месяц — день за днём')}</Text>
        <Ionicons name="chevron-forward" size={16} color={palette.textSecondary} />
      </Press>

      {/* The year's story lives on its own screen, and this is its door: the
          web keeps it in the main navigation, the phone keeps it with the
          other looks back at the numbers. */}
      <Press style={styles.reportDoor} onPress={() => router.push('/year')}>
        <Ionicons name="trophy-outline" size={18} color={palette.accent} />
        <Text style={styles.reportDoorText}>{t('Твой год — итоги, рекорды, лучшие дни')}</Text>
        <Ionicons name="chevron-forward" size={16} color={palette.textSecondary} />
      </Press>

      <WeekStoryCard palette={palette} />

      <CitiesCard palette={palette} />

      <YearHeatCard palette={palette} />

      <WeatherEffectCard palette={palette} />

      <TrophyShelf palette={palette} />

      <RecordsHealthCard palette={palette} />
    </ScrollView>
    </GestureDetector>
  );
}

function Kpi({
  palette,
  label,
  value,
  amount,
  change,
  sign,
  strong = false,
}: {
  palette: Palette;
  label: string;
  /** A formatted figure, where the currency has to be decided by the caller. */
  value?: string;
  /** A plain count, which can be rolled rather than swapped. */
  amount?: number;
  /** The headline's own sign, where it has one. */
  sign?: number;
  /** Per cent against the same period before. Null where there is none. */
  change?: number | null;
  strong?: boolean;
}) {
  const styles = makeStyles(palette);

  return (
    <View style={styles.kpi}>
      <Text style={styles.kpiLabel}>{label}</Text>

      {amount === undefined ? (
        <Text style={[styles.kpiValue, strong && styles.kpiValueStrong, strong && toneOf(palette, sign)]}>
          {value}
        </Text>
      ) : (
        <Roll
          value={amount}
          style={[styles.kpiValue, strong && styles.kpiValueStrong, strong && toneOf(palette, sign)]}
        />
      )}

      {/* Zero is worth saying — "the same as last month" is an answer. Null is
          not: it means there was nothing to divide by. */}
      {change !== null && change !== undefined && (
        <Text
          style={[
            styles.kpiChange,
            change > 0 && { color: palette.good },
            change < 0 && { color: palette.danger },
          ]}
        >
          {change > 0 ? '↑' : change < 0 ? '↓' : '='} {Math.abs(change)}%
        </Text>
      )}
    </View>
  );
}

/** Green for money made, red for money lost, plain ink for nought. */
const toneOf = (palette: Palette, sign: number | undefined) =>
  sign === undefined || sign > 0
    ? null
    : sign < 0
      ? { color: palette.danger }
      : { color: palette.text };

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    // The last card ended flush against the tab bar; every other screen
    // leaves room for it.
    content: { padding: 14, gap: 10, paddingBottom: 44 },
    title: { fontSize: FontSize['3xl'], fontWeight: '800', color: palette.text, letterSpacing: -0.5 },
    titleRow: {
      flexDirection: 'row',
      alignItems: 'baseline',
      justifyContent: 'space-between',
      gap: 8,
    },
    compareLink: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '600' },
    toolbar: { flexDirection: 'row', alignItems: 'center', gap: 6 },
    segment: {
      paddingHorizontal: 12,
      paddingVertical: 7,
      borderRadius: 12,
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
    },
    segmentOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    segmentText: { color: palette.text, fontSize: FontSize.sm, fontWeight: '600' },
    segmentTextOn: { color: palette.accentInk },
    spacer: { flex: 1 },
    navButton: {
      width: 30,
      height: 30,
      borderRadius: 10,
      alignItems: 'center',
      justifyContent: 'center',
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
    },
    navText: { color: palette.text, fontSize: FontSize.xl, lineHeight: 20 },
    period: { color: palette.text, fontSize: FontSize.sm, fontWeight: '600', textTransform: 'capitalize', minWidth: 92, textAlign: 'center' },
    error: { color: palette.danger },
    against: {
      color: palette.textSecondary,
      fontSize: FontSize.sm,
      textAlign: 'center',
      marginTop: -2,
    },
    kpis: { flexDirection: 'row', flexWrap: 'wrap', gap: 8 },
    kpi: {
      flexGrow: 1,
      flexBasis: '46%',
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 16,
      padding: 12,
      gap: 2,
    },
    kpiChange: {
      color: palette.textSecondary,
      fontSize: FontSize.xs,
      fontWeight: '800',
      fontVariant: ['tabular-nums'],
      marginTop: 1,
    },
    kpiLabel: { color: palette.textSecondary, fontSize: FontSize.xs, fontWeight: '600' },
    kpiValue: { color: palette.text, fontSize: FontSize['2xl'], fontWeight: '800', fontVariant: ['tabular-nums'] },
    kpiValueStrong: { color: palette.good, fontSize: FontSize['3xl'] },
    reportDoor: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 10,
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 14,
      paddingHorizontal: 14,
      paddingVertical: 13,
    },
    reportDoorText: { color: palette.text, fontSize: FontSize.md, flex: 1 },

    card: {
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 18,
      padding: 14,
      gap: 10,
    },
    convertedTotal: { color: palette.good, fontSize: FontSize['3xl'], fontWeight: '800', marginTop: 4 },
    placeRow: { flexDirection: 'row', alignItems: 'center', gap: 10, marginTop: 10 },
    placeDot: { width: 9, height: 9, borderRadius: 999 },
    grow: { flex: 1, minWidth: 0 },
    placeName: { color: palette.text, fontSize: FontSize.base, fontWeight: '600' },
    placeMeta: { color: palette.textSecondary, fontSize: FontSize.xs, marginTop: 2 },
    placeMoney: { alignItems: 'flex-end' },
    placeHour: { color: palette.text, fontSize: FontSize.lg, fontWeight: '800' },
    placeHourUnit: { color: palette.textSecondary, fontSize: FontSize.xs, fontWeight: '600' },
    placeWas: { color: palette.textSecondary, fontSize: FontSize['2xs'], marginTop: 2 },
    convertRow: { flexDirection: 'row', alignItems: 'baseline', justifyContent: 'space-between', gap: 10, marginTop: 6 },
    convertPlace: { color: palette.textSecondary, fontSize: FontSize.sm, flexShrink: 1 },
    convertCode: { color: palette.textSecondary, fontSize: FontSize['2xs'] },
    convertValue: { color: palette.text, fontSize: FontSize.sm },
    convertStrong: { color: palette.text, fontWeight: '700' },
    convertRate: { color: palette.textSecondary, fontSize: FontSize['2xs'], marginTop: 10 },
    convertMissing: { color: palette.danger, fontSize: FontSize.xs, marginTop: 6, lineHeight: 17 },
    cardTitle: { color: palette.text, fontSize: FontSize.base, fontWeight: '800' },
  });
