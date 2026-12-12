import { Ionicons } from '@expo/vector-icons';
import { useKeepAwake } from 'expo-keep-awake';
import { useRouter } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { ActivityIndicator, StyleSheet, Text, useColorScheme, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Appear, Press, Roll } from '@/components/motion';
import { Ring } from '@/components/ring';
import { Colors, Palette, FontSize } from '@/constants/theme';
import { clockOf as clock, pad } from '@/lib/calendar';
import { stopwatch } from '@/lib/format';
import { writeDiscardedShift, writeFinishedShift } from '@/lib/live-finish';
import { spanMinutes } from '@/lib/real-hours';
import { money } from '@/lib/types';
import { useAutoStart } from '@/store/autostart';
import {
  breakSeconds,
  forgotten,
  liveWindow,
  onBreak,
  planEndsClock,
  plannedEndFits,
  plannedEndInstant,
  useLive,
} from '@/store/live';
import { t, tf } from '@/lib/i18n';
import { buzz } from '@/lib/haptics';

/** Minutes from midnight, so a shift ending after it still measures forwards. */
const minutesOf = (time: string) => {
  const [hours, minutes] = time.slice(0, 5).split(':').map(Number);

  return hours * 60 + minutes;
};

/** The shift, live. */
export default function LiveScreen() {
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const insets = useSafeAreaInsets();
  const router = useRouter();
  const live = useLive((state) => state.live);
  const clear = useLive((state) => state.clear);
  const toggleBreak = useLive((state) => state.toggleBreak);
  const markFired = useAutoStart((state) => state.markFired);

  // A shift is hours long and the phone is on a bar.
  useKeepAwake();

  const [now, setNow] = useState(Date.now());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const hoursMarked = useRef(0);
  const running = useRef(false);
  const leaving = useRef(false);

  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);

    return () => clearInterval(timer);
  }, []);

  // The clock closing itself with this screen open: there is nothing left to
  // watch, and the calendar underneath says what happened.
  useEffect(() => {
    if (live !== null) running.current = true;
    else if (running.current && !leaving.current && router.canGoBack()) router.back();
  }, [live, router]);

  const styles = makeStyles(palette);

  if (live === null) {
    /* The screen still has to be a screen when there is nothing running. */
    return (
      <View style={[styles.screen, styles.empty, { paddingTop: insets.top + 40 }]}>
        <Text style={styles.emptyMark}>⏱️</Text>
        <Text style={styles.emptyTitle}>{t('Смена не запущена')}</Text>
        <Text style={styles.emptyHint}>
          {t('Запущенная смена считает часы и деньги сама, даже с закрытым приложением. Начать можно с календаря — сегодняшним шаблоном, в одно нажатие.')}
        </Text>

        <Press style={styles.emptyButton} onPress={() => router.replace('/')}>
          <Text style={styles.emptyButtonText}>{t('В календарь')}</Text>
        </Press>

        <Press style={styles.quiet} onPress={() => router.back()}>
          <Text style={styles.quietText}>{t('Назад')}</Text>
        </Press>
      </View>
    );
  }

  const started = new Date(live.startedAt);
  const elapsed = Math.max(0, Math.floor((now - started.getTime()) / 1000));
  const resting = onBreak(live);
  const paused = breakSeconds(live, now);
  const paid = Math.max(0, elapsed - paused);
  const earnedNow = live.hourlyRate !== null ? (paid / 3600) * live.hourlyRate : null;

  // The planned length, wrapping midnight, so a 17:00–01:00 shift is eight hours rather than minus sixteen,
  // and measured in real time, so the night the clocks go back has nine of them to count down, as it is paid.
  const planStartText = live.plannedStart ?? `${pad(started.getHours())}:${pad(started.getMinutes())}`;
  const planMinutes =
    live.plannedStart
      ? spanMinutes(live.date, planStartText, live.plannedEnd) || 24 * 60
      : (minutesOf(live.plannedEnd) - minutesOf(planStartText) + 24 * 60) % (24 * 60) || 24 * 60;
  const leftSeconds = planMinutes * 60 - paid;

  // A tap on the hour. It is the only thing this screen says out loud, and it
  // is worth saying: an hour is the unit these people are paid in.
  const wholeHours = Math.floor(paid / 3600);

  if (wholeHours > hoursMarked.current) {
    hoursMarked.current = wholeHours;
    if (wholeHours > 0) buzz.won();
  }

  /** A stopped clock stays stopped, whatever the day still says when this screen closes. */
  const stop = () => {
    leaving.current = true;
    markFired(live.shiftId, live.date);
    clear();
    router.back();
  };

  // With the button forgotten, "now" is a lie; the plan's own end is the
  // honest stamp. The person can still disagree and edit the day after.
  const finish = async (endAt?: string) => {
    setBusy(true);
    setError(null);

    try {
      await writeFinishedShift({ live, endAt });
      buzz.won();
      stop();
    } catch {
      setError(t('Не записалось — попробуйте ещё раз.'));
      buzz.lost();
      setBusy(false);
    }
  };

  // Where the shift closes itself this has to reach the day, or the close
  // would still mark it worked: better to say so than to pretend it stopped.
  const discard = async () => {
    setBusy(true);
    setError(null);

    try {
      await writeDiscardedShift(live);
      stop();
    } catch {
      if (live.autoClock !== true) {
        stop();

        return;
      }

      setError(t('Не записалось — попробуйте ещё раз.'));
      buzz.lost();
      setBusy(false);
    }
  };

  const ringColour = resting ? palette.textSecondary : leftSeconds <= 0 ? palette.good : palette.accent;

  return (
    <View style={[styles.screen, { paddingTop: insets.top + 18, paddingBottom: insets.bottom + 18 }]}>
      <Appear>
        <View style={styles.head}>
          <Text style={styles.title}>
            {live.symbol ?? '🕐'} {live.name}
          </Text>
          <Text style={styles.since}>
            {tf('с {start}', { start: clock(started) })} ·{' '}
            {planEndsClock(live)
              ? `${t('закроется в')} ${clock(liveWindow(live).closes)}`
              : `${t('план до')} ${live.plannedEnd.slice(0, 5)}`}
          </Text>
        </View>
      </Appear>

      {forgotten(live, Date.now()) && (
        <Appear>
          <View style={styles.overdue}>
            <Text style={styles.overdueText}>
              {t('План кончился в')} {live.plannedEnd.slice(0, 5)}. {t('Забыли выключить?')}
            </Text>
            {plannedEndFits(live) && (
              <>
                <Press
                  style={styles.overdueButton}
                  disabled={busy}
                  onPress={() => void finish(plannedEndInstant(live).toISOString())}
                >
                  <Text style={styles.overdueButtonText}>{t('Закрыть по плану')}</Text>
                </Press>
                <Text style={styles.overdueHint}>
                  {t('Запишутся плановые часы, не таймер. «Закончил» ниже — если правда ещё работаете.')}
                </Text>
              </>
            )}
          </View>
        </Appear>
      )}

      <Appear index={1}>
        <Ring
          progress={paid / (planMinutes * 60)}
          colour={ringColour}
          track={palette.backgroundSelected}
        >
          <Text style={[styles.ticker, resting && styles.tickerResting]}>{stopwatch(paid)}</Text>

          {earnedNow !== null ? (
            <>
              <Roll
                value={earnedNow}
                prefix="₴"
                style={[styles.earned, { color: resting ? palette.textSecondary : palette.good }]}
                duration={900}
              />
              {/* The rate times the clock, and nothing else: the night premium, the overtime and the tips all land on the day… */}
              <Text style={styles.noRate}>{t('по ставке')}</Text>
            </>
          ) : (
            <Text style={styles.noRate}>{t('без почасовой ставки')}</Text>
          )}

          <Text style={styles.left}>
            {resting
              ? t('перерыв идёт')
              : leftSeconds > 0
                ? `${t('осталось')} ${stopwatch(leftSeconds)}`
                : `${t('сверх плана')} ${stopwatch(-leftSeconds)}`}
          </Text>
        </Ring>
      </Appear>

      <Appear index={2}>
        <View style={styles.facts}>
          <View style={styles.fact}>
            <Text style={styles.factValue}>{stopwatch(elapsed).slice(0, 5)}</Text>
            <Text style={styles.factLabel}>{t('на месте')}</Text>
          </View>
          <View style={styles.factRule} />
          <View style={styles.fact}>
            <Text style={[styles.factValue, paused > 0 && { color: palette.textSecondary }]}>
              {Math.round(paused / 60)}
            </Text>
            <Text style={styles.factLabel}>{t('мин перерыва')}</Text>
          </View>
          <View style={styles.factRule} />
          <View style={styles.fact}>
            <Text style={styles.factValue}>{live.hourlyRate === null ? '—' : money(live.hourlyRate)}</Text>
            <Text style={styles.factLabel}>{t('за час')}</Text>
          </View>
        </View>
      </Appear>

      {error !== null && <Text style={styles.error}>{error}</Text>}

      <Appear index={3} style={styles.actions}>
        <View style={styles.row}>
          <Press
            checked={resting}
            style={[styles.break, resting && styles.breakOn]}
            onPress={() => {
              toggleBreak();
              buzz.commit();
            }}
          >
            <Ionicons
              name={resting ? 'play' : 'pause'}
              size={17}
              color={resting ? '#fff' : palette.text}
            />
            <Text style={[styles.breakText, resting && styles.breakTextOn]}>
              {resting ? t('Вернулся') : t('Перерыв')}
            </Text>
          </Press>

          <Press style={styles.finish} disabled={busy} onPress={() => void finish()}>
            {busy ? (
              <ActivityIndicator color={palette.accentInk} />
            ) : (
              <>
                <Ionicons name="checkmark" size={18} color={palette.accentInk} />
                <Text style={styles.finishText}>{t('Закончил')}</Text>
              </>
            )}
          </Press>
        </View>

        <Press style={styles.quiet} haptic={false} onPress={() => router.back()}>
          <Text style={styles.quietText}>{t('Свернуть — смена продолжает идти')}</Text>
        </Press>

        <Press
          style={styles.quiet}
          haptic={false}
          disabled={busy}
          onPress={() => void discard()}
        >
          <Text style={[styles.quietText, { color: palette.danger }]}>{t('Отменить без записи')}</Text>
        </Press>
      </Appear>
    </View>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: {
      flex: 1,
      backgroundColor: palette.background,
      alignItems: 'center',
      justifyContent: 'space-between',
      paddingHorizontal: 22,
    },
    head: { alignItems: 'center', gap: 3 },
    title: { fontSize: FontSize['3xl'], fontWeight: '800', color: palette.text, letterSpacing: -0.4 },
    since: { color: palette.textSecondary, fontVariant: ['tabular-nums'], fontSize: FontSize.md },
    hint: { color: palette.textSecondary, fontSize: FontSize.base },

    ticker: {
      fontSize: FontSize.display,
      fontWeight: '800',
      color: palette.text,
      fontVariant: ['tabular-nums'],
      letterSpacing: -1.6,
    },
    tickerResting: { color: palette.textSecondary },
    earned: {
      fontSize: FontSize['4xl'],
      fontWeight: '800',
      fontVariant: ['tabular-nums'],
      textAlign: 'center',
      letterSpacing: -0.6,
      marginTop: 2,
    },
    noRate: { color: palette.textSecondary, fontSize: FontSize.sm, marginTop: 4 },
    left: { color: palette.textSecondary, fontSize: FontSize.sm, marginTop: 6, fontVariant: ['tabular-nums'] },

    facts: {
      flexDirection: 'row',
      alignItems: 'center',
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 18,
      paddingVertical: 12,
      paddingHorizontal: 6,
    },
    fact: { alignItems: 'center', gap: 1, minWidth: 92 },
    factRule: { width: 1, alignSelf: 'stretch', backgroundColor: palette.border },
    factValue: {
      color: palette.text,
      fontSize: FontSize.xl,
      fontWeight: '800',
      fontVariant: ['tabular-nums'],
    },
    factLabel: {
      color: palette.textSecondary,
      fontSize: FontSize.micro,
      fontWeight: '700',
      textTransform: 'uppercase',
      letterSpacing: 0.5,
    },

    error: { color: palette.danger },
    actions: { alignSelf: 'stretch', alignItems: 'center', gap: 2 },
    row: { flexDirection: 'row', gap: 10, alignSelf: 'stretch', marginBottom: 4 },
    break: {
      flex: 1,
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'center',
      gap: 8,
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 18,
      paddingVertical: 16,
    },
    breakOn: { backgroundColor: palette.textSecondary, borderColor: palette.textSecondary },
    breakText: { color: palette.text, fontWeight: '700', fontSize: FontSize.lg },
    breakTextOn: { color: palette.accentInk },
    finish: {
      flex: 1.2,
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'center',
      gap: 8,
      backgroundColor: palette.accent,
      borderRadius: 18,
      paddingVertical: 16,
    },
    finishText: { color: palette.accentInk, fontWeight: '800', fontSize: FontSize.lg },
    overdue: {
      borderWidth: 1,
      borderColor: palette.danger,
      backgroundColor: palette.backgroundElement,
      borderRadius: 14,
      padding: 12,
      marginTop: 12,
    },
    overdueText: { color: palette.text, fontWeight: '700', fontSize: FontSize.md },
    overdueButton: {
      backgroundColor: palette.danger,
      borderRadius: 10,
      alignItems: 'center',
      paddingVertical: 10,
      marginTop: 10,
    },
    overdueButtonText: { color: palette.accentInk, fontWeight: '700' },
    overdueHint: { color: palette.textSecondary, fontSize: FontSize.xs, marginTop: 8, lineHeight: 16 },
    quiet: { paddingVertical: 9 },
    quietText: { color: palette.textSecondary, fontWeight: '600', fontSize: FontSize.md },

    // Centred rather than pushed apart: there is one thing to say here and
    // one thing to press.
    empty: { justifyContent: 'center', gap: 10 },
    emptyMark: { fontSize: FontSize.display },
    emptyTitle: { fontSize: FontSize['2xl'], fontWeight: '800', color: palette.text, letterSpacing: -0.3 },
    emptyHint: {
      color: palette.textSecondary,
      fontSize: FontSize.base,
      lineHeight: 21,
      textAlign: 'center',
      maxWidth: 320,
    },
    emptyButton: {
      backgroundColor: palette.accent,
      borderRadius: 16,
      paddingVertical: 14,
      paddingHorizontal: 26,
      marginTop: 6,
    },
    emptyButtonText: { color: palette.accentInk, fontWeight: '800', fontSize: FontSize.lg },
  });
