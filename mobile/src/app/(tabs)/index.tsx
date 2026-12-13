import { Ionicons } from '@expo/vector-icons';
import { randomUUID } from 'expo-crypto';
import { useFocusEffect, useRouter } from 'expo-router';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ActivityIndicator,
  AppState,
  FlatList,
  NativeScrollEvent,
  NativeSyntheticEvent,
  RefreshControl,
  ScrollView,
  StyleSheet,
  Text,
  useColorScheme,
  useWindowDimensions,
  View,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { useMono } from '@/store/mono';
import { chargesAhead, recurring } from '@/lib/mono-insights';

import { SkiaBriefChart } from '@/components/skia-brief-chart';
import { DailyBrief } from '@/components/daily-brief';
import { DayPeek } from '@/components/day-peek';
import { Floating } from '@/components/floating';
import { FirstShift } from '@/components/first-shift';
import { MonthGrid, PAGE_HEIGHT } from '@/components/month-grid';
import { MonthJump } from '@/components/month-jump';
import { Appear, Press } from '@/components/motion';
import { Brush, brushColour, brushName, brushSymbol, PaintPicker } from '@/components/paint-picker';
import { Colors, Palette, FontSize } from '@/constants/theme';
import { todayIn, useWidget } from '@/lib/use-widget';
import { DemoStrip } from '@/components/demo-strip';
import { api } from '@/lib/api';
import {
  addMonths,
  clockOf,
  currentMonth,
  dayLabel,
  monthsBetween,
  monthBounds,
  monthLabel,
  monthOnly,
  nextDay,
  previousDay,
  runsOf,
  sameWeekdaysIn,
  struckDates,
  todayKey,
  weekOf,
  WEEKDAYS,
  weekdayOf,
  YearMonth,
} from '@/lib/calendar';
import {
  CalendarDayData,
  CalendarEvent,
  DaysResponse,
  DaySave,
  EventSave,
  EventTemplate,
  money,
  ShiftTemplate,
  templateHoursOn,
  toSavePayload,
} from '@/lib/types';
import { WorkPlace } from '@/lib/places';
import { forgotten, liveFrom, liveWindow, planEndsClock, plannedEndInstant, useLive } from '@/store/live';
import { useAutoStart } from '@/store/autostart';
import { dueAutoStart, dueAutoStop, plannedClocks, stopHourFor } from '@/lib/autostart';
import { closesItself, placedWorked, thrownAway, toldNo } from '@/lib/shift-window';
import { writeFinishedShift, writeStartedShift } from '@/lib/live-finish';
import { heldDays, madeOnce, Pending, sendInOrder } from '@/lib/outbox';
import { useOutbox } from '@/store/outbox';
import { t, tf } from '@/lib/i18n';
import { buzz } from '@/lib/haptics';
import { tenth } from '../../lib/format';

/** Three years each way. Further than that and nobody is planning, they are lost. */
const SPAN = 36;
const PAGES = Array.from({ length: SPAN * 2 + 1 }, (_, index) => index);

const monthKeyOf = ({ year, month }: YearMonth) => `${year}-${`${month}`.padStart(2, '0')}`;

interface MonthData {
  days: CalendarDayData[];
  events: CalendarEvent[];
  earned: number;
  planned: number;
  hours: number;
  worked: number;
  aheadDays: number;
}

/** The month, on the platform this app is actually for. */
export default function CalendarScreen() {
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const insets = useSafeAreaInsets();
  const router = useRouter();
  const { width } = useWindowDimensions();
  const live = useLive((state) => state.live);
  const held = useOutbox((state) => state.pending);
  const refused = useOutbox((state) => state.refused);
  const turnedDown = useOutbox((state) => state.turnedDown);
  const retryRefused = useOutbox((state) => state.retryRefused);
  const hydrateOutbox = useOutbox((state) => state.hydrate);
  const holdWrites = useOutbox((state) => state.hold);
  const flushOutbox = useOutbox((state) => state.flush);
  const clearRefused = useOutbox((state) => state.clearRefused);
  const startLive = useLive((state) => state.start);
  const hydrateLive = useLive((state) => state.hydrate);
  const liveReady = useLive((state) => state.ready);

  // Fixed at mount: the pager's index is an offset from here, and an anchor
  // that moved would slide every page sideways under the finger at midnight.
  const anchor = useRef(currentMonth()).current;
  const pager = useRef<FlatList<number>>(null);
  const sheet = useRef<ScrollView>(null);

  const [index, setIndex] = useState(SPAN);
  const indexAt = useRef(SPAN);
  const [months, setMonths] = useState<Record<string, MonthData>>({});
  const asked = useRef(new Set<string>());
  const [templates, setTemplates] = useState<ShiftTemplate[]>([]);
  const [eventTypes, setEventTypes] = useState<EventTemplate[]>([]);
  const [places, setPlaces] = useState<WorkPlace[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [refreshing, setRefreshing] = useState(false);

  const [picking, setPicking] = useState(false);
  const [starting, setStarting] = useState(false);
  const [jumping, setJumping] = useState(false);
  const [peeking, setPeeking] = useState<string | null>(null);
  const [brush, setBrush] = useState<Brush | null>(null);
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const chosenAt = useRef(new Set<string>());
  const stroke = useRef<'add' | 'remove'>('add');
  const [applying, setApplying] = useState(false);
  const [undo, setUndo] = useState<Undo | null>(null);
  const [undoing, setUndoing] = useState(false);
  // A shift that closed itself: said quietly, with the day a tap away.
  const [closed, setClosed] = useState<{ date: string; name: string } | null>(null);

  const month = addMonths(anchor, index - SPAN);
  const today = todayKey();
  // The bank's rhythm on the calendar: days a standing charge usually
  // lands, projected with the same mirrored library the web grid uses.
  const bankItems = useMono((state) => state.items);
  const hydrateMono = useMono((state) => state.hydrate);

  useEffect(() => {
    void hydrateMono();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const paymentDays = useMemo(() => {
    if (bankItems.length === 0) return new Set<string>();

    const back = new Date(Date.now() - 62 * 86400000).toISOString().slice(0, 10);
    const standing = recurring(bankItems, today);

    return new Set(chargesAhead(standing, today, 62).map((charge) => charge.on));
  }, [bankItems, today]);
  const styles = makeStyles(palette);

  const fetchMonth = useCallback(async (at: YearMonth) => {
    const key = monthKeyOf(at);
    const bounds = monthBounds(at);

    try {
      const response = await api<DaysResponse>(
        `/shifter/v1/days?from=${bounds.from}&to=${bounds.to}`,
      );

      setMonths((was) => ({
        ...was,
        [key]: {
          days: response.days,
          events: response.events ?? [],
          earned: response.total_earned,
          planned: response.planned_earned ?? 0,
          hours: response.hours,
          worked: response.days_worked,
          aheadDays: response.days_planned ?? 0,
        },
      }));
      setError(null);
    } catch {
      // Let it be asked for again rather than leaving a month permanently blank.
      asked.current.delete(key);
      setError(t('Не дотянулись до сервера.'));
    }
  }, []);

  /** The page under the thumb and the two either side of it, so a swipe lands on data. */
  const ensure = useCallback(
    (at: number, force = false) => {
      const going: Promise<void>[] = [];

      for (const delta of [0, 1, -1]) {
        const target = addMonths(anchor, at - SPAN + delta);
        const key = monthKeyOf(target);

        if (!force && asked.current.has(key)) continue;

        asked.current.add(key);
        going.push(fetchMonth(target));
      }

      return Promise.all(going).then(() => undefined);
    },
    [anchor, fetchMonth],
  );

  useEffect(() => {
    void ensure(index);
  }, [index, ensure]);

  // Focus, not mount: returning from the day editor must show the edit.
  useFocusEffect(
    useCallback(() => {
      void hydrateLive();
      asked.current.clear();
      void ensure(indexAt.current, true);

      // Coming back to the screen is the most reliable signal the phone gets
      // that the network might be worth trying again.
      void hydrateOutbox().then(() =>
        flushOutbox().then((sent) => {
          if (sent > 0) void ensure(indexAt.current, true);
        }),
      );

      // Separately and forgivingly: the templates are the pencil's palette and the live shift's rate, and the…
      api<ShiftTemplate[]>('/shifter/v1/shifts')
        .then(setTemplates)
        .catch(() => undefined);

      // The other half of the pencil's palette: English on Tuesdays, driving
      // on Saturdays — the things a week is made of that are not shifts.
      api<EventTemplate[]>('/shifter/v1/event-templates')
        .then(setEventTypes)
        .catch(() => undefined);

      // Only for the weekly threshold, which is a property of the place.
      api<WorkPlace[]>('/shifter/v1/locations')
        .then(setPlaces)
        .catch(() => undefined);
    }, [hydrateLive, ensure, hydrateOutbox, flushOutbox]),
  );

  const here = months[monthKeyOf(month)];

  // Everything the widget is allowed to know, written from the figures this screen has already computed — so what…
  const thisMonth = months[monthKeyOf(currentMonth())];

  useWidget({
    today: todayIn(thisMonth?.days ?? []),
    days: thisMonth?.days ?? [],
    monthLabel: monthLabel(currentMonth()),
    monthEarned: thisMonth?.earned ?? 0,
    monthGoal: null,
    monthDays: thisMonth?.worked ?? 0,
  });

  // A page shows the neighbouring months' days in its corners, so it reads from all three.
  const byDate = useMemo(() => {
    const map = new Map<string, CalendarDayData>();

    for (const delta of [-1, 0, 1]) {
      const data = months[monthKeyOf(addMonths(month, delta))];

      for (const day of data?.days ?? []) map.set(day.date, day);
    }

    return map;
  }, [months, month]);

  const events = useMemo(() => {
    const seen = new Map<number, CalendarEvent>();

    for (const delta of [-1, 0, 1]) {
      const data = months[monthKeyOf(addMonths(month, delta))];

      for (const entry of data?.events ?? []) seen.set(entry.id, entry);
    }

    return [...seen.values()];
  }, [months, month]);

  const waiting = useMemo(() => heldDays(held), [held]);

  /** Hours already worked this week, against the place's own threshold. */
  const week = useMemo(() => {
    const keys = weekOf(today);
    const hours = keys.reduce((sum, key) => sum + (byDate.get(key)?.hours ?? 0), 0);

    if (hours <= 0) return null;

    // The lowest threshold among the places actually worked this week: two
    // jobs with different rules is not a reason to warn about neither.
    const worked = new Set(
      keys.flatMap((key) => (byDate.get(key)?.shifts ?? []).map((shift) => shift.shift_id)),
    );
    const ids = new Set(
      templates.filter((one) => worked.has(one.id)).map((one) => one.location_id),
    );
    const limits = places
      .filter((place) => ids.has(place.id) && place.overtime_weekly_hours > 0)
      .map((place) => place.overtime_weekly_hours);

    return { hours, limit: limits.length > 0 ? Math.min(...limits) : null };
  }, [byDate, today, templates, places]);

  // The shifts that start themselves, checked on focus and on a slow tick.
  const autoRules = useAutoStart((state) => state.rules);
  const autoFired = useAutoStart((state) => state.fired);
  const autoReady = useAutoStart((state) => state.ready);
  const hydrateAuto = useAutoStart((state) => state.hydrate);
  const markFired = useAutoStart((state) => state.markFired);

  useEffect(() => {
    void hydrateAuto();
  }, [hydrateAuto]);

  /** A loaded day, whichever month is on screen: the clock runs on today wherever the pager has wandered. */
  const dayAt = useCallback(
    (key: string) => months[key.slice(0, 7)]?.days.find((day) => day.date === key),
    [months],
  );

  useEffect(() => {
    const check = () => {
      // The two things that can say no live on disk, and nobody has read them
      // yet: starting now could be starting twice.
      if (!autoReady || !liveReady) return;

      const date = todayKey();
      const yesterday = previousDay(date);
      const due = dueAutoStart({
        rules: autoRules,
        planned: plannedClocks([dayAt(date), dayAt(yesterday)], templates),
        liveRunning: useLive.getState().live !== null,
        firedToday: autoFired[date] ?? [],
        firedYesterday: autoFired[yesterday] ?? [],
        now: Date.now(),
        today: date,
      });

      if (due === null) return;

      const plan = dayAt(due.date)?.shifts.find((entry) => entry.shift_id === due.shiftId);
      const template = templates.find((entry) => entry.id === due.shiftId);

      if (plan === undefined) return;

      // Fired before started, so a crash between the two cannot loop the
      // start — the worse failure is starting twice, not missing once.
      markFired(due.shiftId, due.date);

      // The chosen hour or the opening, not the moment the app opened: an
      // auto-start is a statement about when work began.
      const shift = liveFrom(due.date, plan, template, due.startedAt);

      startLive(shift);

      // An hour somebody chose is a start the plan knows nothing about.
      if (due.ruled) void writeStartedShift(shift).catch(() => undefined);
    };

    check();

    const tick = setInterval(check, 30_000);

    return () => clearInterval(tick);
  }, [autoReady, liveReady, autoRules, autoFired, dayAt, templates, startLive, markFired]);

  // Only when a fresher day arrives, not on the tick: what is loaded here can
  // be older than an edit just made in the day screen, which followed already.
  useEffect(() => {
    const running = useLive.getState().live;

    if (running === null) return;

    const entry = dayAt(running.date)?.shifts.find((row) => row.shift_id === running.shiftId);
    const template = templates.find((row) => row.id === running.shiftId);

    if (entry === undefined) return;

    // Discarded on another device: there is nothing to record, and no close
    // coming to end it.
    if (thrownAway(entry, running.autoClock)) {
      markFired(running.shiftId, running.date);
      useLive.getState().clear();

      return;
    }

    useLive
      .getState()
      .follow(entry, template === undefined ? undefined : closesItself(template, entry));
  }, [dayAt, templates, live?.date, live?.shiftId, markFired]);

  // Not one out for cover: its clock would be stopped unrecorded at the close.
  const startable = useMemo(
    () => byDate.get(today)?.shifts.find((entry) => !entry.worked && !entry.needs_cover) ?? null,
    [byDate, today],
  );

  const onScroll = (event: NativeSyntheticEvent<NativeScrollEvent>) => {
    const at = Math.round(event.nativeEvent.contentOffset.x / width);

    if (at === indexAt.current || at < 0 || at > SPAN * 2) return;

    setUndo(null);
    indexAt.current = at;
    setIndex(at);
  };

  const goTo = (at: number) => {
    const far = Math.abs(at - indexAt.current) > 2;

    setUndo(null);
    indexAt.current = at;
    setIndex(at);
    // Animating a jump of twenty months means watching twenty months go past.
    // Near enough to be a step keeps the animation; a jump is a cut.
    pager.current?.scrollToIndex({ index: at, animated: !far });
  };

  // ---- the pencil ----

  const clearPaint = () => {
    chosenAt.current = new Set();
    setChosen(new Set());
    setBrush(null);
  };

  const onPaint = useCallback((key: string, first: boolean) => {
    const set = chosenAt.current;

    // The cell the finger lands on decides what the whole stroke does.
    if (first) stroke.current = set.has(key) ? 'remove' : 'add';

    if (stroke.current === 'add') {
      if (set.has(key)) return;
      set.add(key);
    } else {
      if (!set.has(key)) return;
      set.delete(key);
    }

    buzz.choose();
    setChosen(new Set(set));
  }, []);

  /** Sends a run of writes, and puts aside whatever the network would not take. */
  const post = useCallback(
    async (writes: Omit<Pending, 'id' | 'at'>[]) => {
      // The server answering "no" is a different thing from never reaching
      // it, or from being asked to wait: only the second two are worth
      // holding on to, and a refusal for the pace of a stroke is one of them.
      const { answers, left } = await sendInOrder(writes, (write) =>
        api<unknown>(write.path, { method: write.method, body: write.body ?? undefined }),
      );

      if (left.length > 0) await holdWrites(left);

      return { kept: left.length, answers };
    },
    [holdWrites],
  );

  const refresh = useCallback(() => {
    asked.current.clear();

    return ensure(indexAt.current, true);
  }, [ensure]);

  // Coming back to the front is when a day is most likely to have moved on
  // without the phone: the shift may have closed itself in the small hours.
  useEffect(() => {
    const sub = AppState.addEventListener('change', (next) => {
      if (next !== 'active') return;

      void refresh();
      api<ShiftTemplate[]>('/shifter/v1/shifts')
        .then(setTemplates)
        .catch(() => undefined);
    });

    return () => sub.remove();
  }, [refresh]);

  // …and the shifts that close themselves.
  const closing = useRef(false);

  useEffect(() => {
    const check = () => {
      const live = useLive.getState().live;

      if (live === null || closing.current) return;

      const rule = autoRules.find((entry) => entry.shiftId === live.shiftId);
      const template = templates.find((entry) => entry.id === live.shiftId);
      const entry = dayAt(live.date)?.shifts.find((row) => row.shift_id === live.shiftId);
      // Back on Planned with the close told to keep out: somebody answered it,
      // perhaps by starting this very clock, and it is theirs to finish now.
      const closes = closesItself(template, entry) ? liveWindow(live).closes.getTime() : null;
      const due = dueAutoStop({
        stopAt: toldNo(entry) ? null : stopHourFor(rule, template, live.plannedEnd),
        startedMs: new Date(live.startedAt).getTime(),
        plannedEndMs: plannedEndInstant(live).getTime(),
        closesMs: closes,
        now: Date.now(),
      });

      if (due === null) return;

      closing.current = true;

      void writeFinishedShift({
        live,
        endAt: due.endsAt,
        closing: true,
        atHour: !due.closing,
        atLimit: due.atLimit,
      })
        .then((outcome) => {
          const running = useLive.getState().live;

          if (
            outcome !== 'wait'
            && running?.date === live.date
            && running.shiftId === live.shiftId
          ) {
            markFired(live.shiftId, live.date);
            useLive.getState().clear();
          }

          if (outcome === 'written') setClosed({ date: live.date, name: live.name });

          void refresh();
        })
        // A network that is down does not lose the shift: the marker stays,
        // the next tick tries again, and the button still works meanwhile.
        .catch(() => undefined)
        .finally(() => {
          closing.current = false;
        });
    };

    check();

    const tick = setInterval(check, 30_000);

    return () => clearInterval(tick);
  }, [autoRules, templates, dayAt, refresh, markFired]);

  useEffect(() => {
    if (closed === null) return;

    const timer = setTimeout(() => setClosed(null), 8_000);

    return () => clearTimeout(timer);
  }, [closed]);

  const writeDay = useCallback(
    async (key: string, payload: DaySave) => {
      await post([
        {
          method: 'PUT',
          path: `/shifter/v1/days/${key}`,
          body: payload,
          base: toSavePayload(dayAt(key)),
          days: [key],
          label: dayLabel(key),
        },
      ]);
      await refresh();
      buzz.won();
    },
    [post, refresh, dayAt],
  );

  const apply = async () => {
    if (brush === null || chosen.size === 0) return;

    setApplying(true);
    setError(null);

    const keys = [...chosen].sort();
    const label = `${brushName(brush)} · ${keys.length} ${dayWord(keys.length)}`;
    const writes: Omit<Pending, 'id' | 'at'>[] = [];
    // What these days looked like before the stroke, captured before anything is mutated.
    const before: { key: string; payload: DaySave }[] = [];
    const wiped: EventSave[] = [];

    if (brush.kind === 'event') {
      // Contiguous days become one event each: a fortnight of leave reads as "Отпуск, 14 дней" and comes off in one…
      const runs = (brush.cost ?? 0) > 0
        ? keys.map((key) => ({ from: key, to: key }))
        : runsOf(keys);

      for (const run of runs) {
        const body: EventSave = {
          name: brush.name,
          symbol: brush.symbol,
          colour: brush.colour,
          start_date: run.from,
          end_date: run.to,
          start_time: brush.startTime ?? null,
          end_time: brush.endTime ?? null,
          note: null,
          kind: brush.eventKind,
          cost: brush.cost ?? 0,
          template_id: brush.templateId ?? null,
        };

        writes.push({
          method: 'POST',
          path: '/shifter/v1/events',
          body: madeOnce(body, randomUUID),
          days: keys.filter((key) => key >= run.from && key <= run.to),
          label,
        });
      }
    } else if (brush.kind === 'shift') {
      // The server has taken a whole stroke in one request since the site learned to drag, and it draws the line…
      writes.push({
        method: 'POST',
        path: '/shifter/v1/days/bulk',
        body: { dates: keys, shift_id: brush.template.id, mode: 'add' },
        days: keys,
        label,
      });
    } else {
      for (const key of keys) {
        const payload: DaySave = toSavePayload(byDate.get(key));

        before.push({ key, payload: toSavePayload(byDate.get(key)) });

        if (brush.kind === 'erase') {
          if (!payload.shifts.some((entry) => !entry.worked)) {
            before.pop();
            continue;
          }

          // The past is not rewritten: a day already worked keeps its shift
          // and the money on it, whatever the eraser is dragged over.
          payload.shifts = payload.shifts.filter((entry) => entry.worked);
        } else if (brush.kind === 'worked') {
          if (!payload.shifts.some((entry) => !entry.worked)) {
            before.pop();
            continue;
          }

          // Only what was planned turns over.
          payload.shifts = payload.shifts.map((entry) => ({ ...entry, worked: true }));
        }

        writes.push({
          method: 'PUT',
          path: `/shifter/v1/days/${key}`,
          body: payload,
          base: toSavePayload(byDate.get(key)),
          days: [key],
          label,
        });
      }

      if (brush.kind === 'erase') {
        // An event only goes if the whole of it was painted over. Rubbing out
        // one day of a fortnight cannot be a request to delete the fortnight.
        const gone = new Set(keys);

        for (const entry of events) {
          let whole = true;

          for (let at = entry.start_date; at <= entry.end_date && whole; at = nextDay(at)) {
            whole = gone.has(at);
          }

          if (whole) {
            wiped.push({
              name: entry.name,
              symbol: entry.symbol,
              colour: entry.colour,
              start_date: entry.start_date,
              end_date: entry.end_date,
              start_time: entry.start_time,
              end_time: entry.end_time,
              note: entry.note,
              kind: entry.kind,
            });
            writes.push({
              method: 'DELETE',
              path: `/shifter/v1/events/${entry.id}`,
              body: null,
              days: keys,
              label,
            });
          }
        }
      }
    }

    try {
      const { kept, answers } = await post(writes);

      clearPaint();
      void refresh();
      buzz.won();

      // Offered only when the whole stroke went.
      setUndo(kept > 0 ? null : undoFor(brush, keys, before, wiped, answers, label));

      // The bar above already counts the days; this only has to say why they
      // are not on the calendar yet.
      if (kept > 0) setError(t('Сети нет — сохраним, когда она вернётся.'));
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : t('Не сохранилось.'));
      buzz.lost();
    } finally {
      setApplying(false);
    }
  };

  const takeBack = async () => {
    if (undo === null) return;

    setUndoing(true);

    try {
      await post(writesToUndo(undo));
      setUndo(null);
      void refresh();
      buzz.won();
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : t('Не отменилось.'));
    } finally {
      setUndoing(false);
    }
  };

  const painted = chosen.size;

  // "Каждый вторник и четверг" is the commonest shape a rota takes, and it is the one the pencil is worst at…
  const spread = useMemo(() => {
    if (brush === null || chosen.size === 0) return null;

    const rest = sameWeekdaysIn(month, chosen).filter((key) => !chosen.has(key));

    if (rest.length === 0) return null;

    const names = [...new Set([...chosen].map(weekdayOf))].sort().map((at) => WEEKDAYS[at]);

    return { keys: rest, label: `+ ${t('все')} ${names.join(', ')}` };
  }, [brush, chosen, month]);

  const chooseAll = (keys: string[]) => {
    const next = new Set(chosen);

    for (const key of keys) next.add(key);

    chosenAt.current = next;
    setChosen(next);
    buzz.touch();
  };

  // What this stroke is about to do, before it does it.
  const preview = useMemo(() => {
    if (brush === null) return null;

    const keys = [...chosen];

    if (brush.kind === 'event') {
      // A lesson at 400 costs 400 each time it comes round, so the bar shows
      // what the whole stroke will cost — and marks it as money leaving.
      const each = brush.cost ?? 0;

      return {
        left: `${keys.length}`,
        leftLabel: dayWord(keys.length),
        right: each > 0 ? `− ${money(each * keys.length)}` : null,
        note:
          each > 0
            ? t('Трата считается отдельно — из заработка не вычитается.')
            : t('События не считаются деньгами — они только занимают день.'),
      };
    }

    // Both of these act on the plans a day already has, so they count the same
    // way: how many of the painted days actually have one.
    if (brush.kind === 'erase' || brush.kind === 'worked') {
      const hit = keys.filter((key) =>
        (byDate.get(key)?.shifts ?? []).some((entry) => !entry.worked),
      );
      const amount = hit.reduce((sum, key) => sum + (byDate.get(key)?.planned ?? 0), 0);
      const erasing = brush.kind === 'erase';

      return {
        left: `${hit.length}`,
        leftLabel: hit.length === keys.length ? dayWord(hit.length) : `${t('из')} ${keys.length}`,
        right: amount > 0 ? `${erasing ? '−' : '+'} ${money(amount)}` : null,
        note: erasing
          ? t('Отработанные дни и их деньги останутся на месте.')
          : t('Плановые смены этих дней станут отработанными.'),
      };
    }

    const adds = keys.filter(
      (key) => !(byDate.get(key)?.shifts ?? []).some((entry) => entry.shift_id === brush.template.id),
    );
    const hours = adds.reduce((sum, key) => sum + templateHoursOn(brush.template, key), 0);
    const hourly = brush.template.salary_period === 'hour';
    // The server files a shift already over as worked and one ahead as a plan.
    const behind = adds.filter((key) => placedWorked(brush.template, key)).length;

    return {
      left: `${adds.length}`,
      leftLabel: adds.length === keys.length ? dayWord(adds.length) : `${t('из')} ${keys.length}`,
      right: hourly && brush.template.salary_amount !== null && brush.template.salary_amount > 0
        ? `+ ${money(hours * brush.template.salary_amount)}`
        : null,
      note:
        adds.length === 0
          ? t('Эти дни уже с этой сменой')
          : behind === 0
            ? `${t('Примерно')} ${Math.round(hours)} ${t('ч в план')}`
            : behind === adds.length
              ? t('Эти дни уже прошли — отметятся отработанными')
              : `${behind} ${dayWord(behind)} ${t('отметятся отработанными, остальные — в план')}`,
    };
  }, [brush, chosen, byDate, today]);

  return (
    <View style={styles.screen}>
      <ScrollView
        ref={sheet}
        contentContainerStyle={[styles.content, { paddingTop: insets.top + 8 }]}
        scrollEnabled={brush === null}
        refreshControl={
          <RefreshControl
            refreshing={refreshing}
            onRefresh={() => {
              setRefreshing(true);
              void refresh().finally(() => setRefreshing(false));
            }}
          />
        }
      >
        <DemoStrip palette={palette} />

        <View style={styles.headerRow}>
          <Press
            style={styles.headerText}
            onPress={() => setJumping(true)}
            accessibilityLabel={t("Перейти к другому месяцу")}
          >
            <Text style={styles.month}>{monthOnly(month)}</Text>
            <Text style={styles.year}>{month.year}</Text>
            <Ionicons name="chevron-down" size={15} color={palette.textSecondary} />
          </Press>

          {index !== SPAN && (
            <Press style={styles.todayChip} onPress={() => goTo(SPAN)}>
              <Ionicons
                name={index > SPAN ? 'arrow-back' : 'arrow-forward'}
                size={13}
                color={palette.accent}
              />
              <Text style={styles.todayChipText}>{t('Сегодня')}</Text>
            </Press>
          )}

          <Press accessibilityLabel={t('Поиск')} onPress={() => router.push('/search')} hitSlop={8}>
            <Ionicons name="search" size={21} color={palette.textSecondary} />
          </Press>
          <Press accessibilityLabel={t('Снять график')} onPress={() => router.push('/import')} hitSlop={8}>
            <Ionicons name="camera-outline" size={22} color={palette.textSecondary} />
          </Press>
          <Press accessibilityLabel={t('Настройки')} onPress={() => router.push('/settings')} hitSlop={8}>
            <Ionicons name="settings-outline" size={21} color={palette.textSecondary} />
          </Press>
        </View>

        {brush === null && templates.length === 0 && here !== undefined && (
          <Press style={styles.begin} onPress={() => setStarting(true)}>
            <Text style={styles.beginMark}>🍸</Text>
            <View style={styles.beginText}>
              <Text style={styles.beginTitle}>{t('Начните со своей смены')}</Text>
              <Text style={styles.beginBody}>{t('Когда вы работаете и сколько платят — дальше календарь считает сам.')}</Text>
            </View>
            <Ionicons name="chevron-forward" size={18} color={palette.accent} />
          </Press>
        )}

        {brush === null && templates.length > 0 && (
        <Appear>
        <View style={styles.stats}>
          <Stat
            styles={styles}
            value={money(here?.earned ?? 0)}
            label={t("заработано")}
            extra={(here?.planned ?? 0) > 0 ? `+ ${money(here!.planned)} ${t('впереди')}` : null}
          />
          <Stat
            styles={styles}
            value={`${here?.worked ?? 0}`}
            label={t("смен")}
            extra={(here?.aheadDays ?? 0) > 0 ? `+ ${here!.aheadDays} ${t('в плане')}` : null}
          />
          <Stat styles={styles} value={`${Math.round(here?.hours ?? 0)}`} label={t("часов")} extra={null} />
        </View>
        </Appear>
        )}

        {error !== null && <Text style={styles.error}>{error}</Text>}

        {held.length > 0 && (
          <Press
            style={styles.heldBar}
            onPress={() => {
              void flushOutbox().then((sent) => {
                if (sent > 0) void refresh();
              });
            }}
          >
            <Ionicons name="cloud-offline-outline" size={17} color={palette.textSecondary} />
            <Text style={styles.heldText}>
              {waiting.size} {dayWord(waiting.size)}{' '}
              {waiting.size === 1 ? t('ждёт отправки') : t('ждут отправки')}
            </Text>
            <Text style={styles.heldAction}>{t('Отправить')}</Text>
          </Press>
        )}

        {refused > 0 && (
          <View style={styles.refusedBar}>
            <View style={styles.refusedHead}>
              <Ionicons name="alert-circle-outline" size={17} color={palette.danger} />
              <Text style={styles.refusedText}>
                {t('Сервер не принял')} {refused} {changeWord(refused)}. {t('Проверьте эти дни:')}
              </Text>
            </View>
            {/* Each day opens where it can be put right; a write with no day says what it was. */}
            <View style={styles.refusedMarks}>
              {[...new Set(turnedDown.flatMap((entry) => entry.days))].sort().map((date) => (
                <Press key={date} style={styles.refusedDay} onPress={() => router.push(`/day/${date}`)}>
                  <Text style={styles.refusedDayText}>{dayLabel(date)}</Text>
                </Press>
              ))}
              {turnedDown
                .filter((entry) => entry.days.length === 0)
                .map((entry) => (
                  <Text key={entry.id} style={styles.refusedLabel}>
                    {entry.label}
                  </Text>
                ))}
            </View>
            <View style={styles.refusedActions}>
              <Press
                hitSlop={8}
                onPress={() => {
                  void retryRefused().then((sent) => {
                    if (sent > 0) void refresh();
                  });
                }}
              >
                <Text style={styles.heldAction}>{t('Отправить снова')}</Text>
              </Press>
              <Press hitSlop={8} onPress={() => void clearRefused()}>
                <Text style={styles.refusedDismiss}>{t('Убрать')}</Text>
              </Press>
            </View>
          </View>
        )}

        <FlatList
          ref={pager}
          data={PAGES}
          horizontal
          pagingEnabled
          showsHorizontalScrollIndicator={false}
          // A stroke must not turn into a page turn: while the pencil is out,
          // sideways belongs to the pencil.
          scrollEnabled={brush === null}
          initialScrollIndex={SPAN}
          getItemLayout={(_, at) => ({ length: width, offset: width * at, index: at })}
          keyExtractor={(item) => `${item}`}
          onScroll={onScroll}
          scrollEventThrottle={16}
          windowSize={3}
          initialNumToRender={1}
          maxToRenderPerBatch={2}
          style={{ width, height: PAGE_HEIGHT, marginHorizontal: -14 }}
          renderItem={({ item }) => (
            <View style={{ width }}>
              <MonthGrid
                month={addMonths(anchor, item - SPAN)}
                days={byDate}
                events={events}
                today={today}
                held={waiting}
                palette={palette}
                paymentDays={paymentDays}
                painting={brush !== null}
                selected={chosen}
                paint={
                  brush === null
                    ? null
                    : { colour: brushColour(brush, palette), symbol: brushSymbol(brush) }
                }
                onPaint={onPaint}
                onOpen={setPeeking}
              />
            </View>
          )}
        />

        <Text style={styles.hint}>
          {brush === null
            ? t('Свайпайте месяцы, тапайте день. Карандаш закрашивает сразу несколько.')
            : t('Проведите пальцем по дням — они закрасятся. Ещё раз — снимется.')}
        </Text>

        {brush !== null && painted > 0 && (
          <View style={styles.quickRow}>
            {spread !== null && (
              <Press style={styles.quick} onPress={() => chooseAll(spread.keys)}>
                <Text style={styles.quickText}>{spread.label}</Text>
              </Press>
            )}
            <Press
              style={styles.quick}
              onPress={() => {
                chosenAt.current = new Set();
                setChosen(new Set());
              }}
            >
              <Text style={styles.quickText}>{t('Снять всё')}</Text>
            </Press>
          </View>
        )}

        {preview !== null && painted > 0 && (
          <View style={styles.preview}>
            <View style={styles.previewHalf}>
              <Text style={styles.previewValue}>{preview.left}</Text>
              <Text style={styles.previewLabel}>{preview.leftLabel}</Text>
            </View>

            {preview.right !== null && (
              <>
                <View style={styles.previewRule} />
                <View style={styles.previewHalf}>
                  <Text style={[styles.previewValue, { color: brushColour(brush!, palette) }]}>
                    {preview.right}
                  </Text>
                  <Text style={styles.previewLabel}>
                    {brush!.kind === 'shift' ? t('по ставке') : t('в заработке')}
                  </Text>
                </View>
              </>
            )}
          </View>
        )}

        {preview !== null && painted > 0 && (
          <Text style={styles.previewNote}>{preview.note}</Text>
        )}

        {brush === null && week !== null && week.limit !== null && (
          <Appear index={1}>
            <View
              style={[
                styles.week,
                week.hours >= week.limit && styles.weekOver,
                week.hours >= week.limit * 0.9 && week.hours < week.limit && styles.weekNear,
              ]}
            >
              <Ionicons
                name={week.hours >= week.limit ? 'alert-circle' : 'time-outline'}
                size={17}
                color={week.hours >= week.limit ? palette.danger : palette.textSecondary}
              />
              <Text style={styles.weekText}>
                {t('На этой неделе')} {tenth(week.hours)} {t('из')}{' '}
                {week.limit} {t('ч')}
                {week.hours >= week.limit
                  ? ` · ${t('дальше идут сверхурочные')}`
                  : week.hours >= week.limit * 0.9
                    ? ` · ${t('норма почти вышла')}`
                    : ''}
              </Text>
            </View>
          </Appear>
        )}

        {brush === null && live !== null && (
          <Appear index={1}>
          <Press
            style={[styles.liveCard, forgotten(live, Date.now()) && styles.liveCardOverdue]}
            onPress={() => router.push('/live')}
          >
            <View style={[styles.liveDot, forgotten(live, Date.now()) && { backgroundColor: palette.danger }]} />
            <Text style={styles.liveText}>
              {forgotten(live, Date.now())
                ? `${t('Смена всё ещё идёт')} — ${t('план кончился в')} ${live.plannedEnd.slice(0, 5)}`
                : `${tf('Смена идёт: {name} с {start}', {
                    name: `${live.symbol ?? '🕐'} ${live.name}`,
                    start: clockOf(new Date(live.startedAt)),
                  })}${
                    planEndsClock(live)
                      ? ` · ${t('закроется в')} ${clockOf(liveWindow(live).closes)}`
                      : ''
                  }`}
            </Text>
            <Ionicons name="chevron-forward" size={16} color={palette.accent} />
          </Press>
          </Appear>
        )}

        {brush === null && live === null && startable !== null && (
          <Press
            style={styles.startButton}
            onPress={() => {
              const shift = liveFrom(
                today,
                startable,
                templates.find((entry) => entry.id === startable.shift_id),
                new Date().toISOString(),
              );

              // Fired as well, or finishing it early would leave a planned
              // shift in its window and the clock would open straight back up.
              markFired(shift.shiftId, shift.date);
              startLive(shift);
              void writeStartedShift(shift)
                .then(refresh)
                .catch(() => undefined);
              router.push('/live');
            }}
          >
            <Ionicons name="play" size={16} color={palette.accentInk} />
            <Text style={styles.startText}>
              {t('Начать смену')} · {startable.symbol ?? ''} {startable.name}
            </Text>
          </Press>
        )}

        {brush === null && (
          <Appear index={2}>
            <DailyBrief palette={palette} onOpen={() => router.push('/assistant')} />
            <SkiaBriefChart palette={palette} days={thisMonth?.days ?? []} />
          </Appear>
        )}
      </ScrollView>

      {brush === null && closed !== null && (
        <Floating
          palette={palette}
          style={[styles.bar, { bottom: insets.bottom + (undo === null ? 88 : 150) }]}
        >
          <Press
            style={styles.closedNote}
            haptic={false}
            onPress={() => {
              const date = closed.date;

              setClosed(null);
              router.push(`/day/${date}`);
            }}
          >
            <Ionicons name="time-outline" size={19} color={palette.textSecondary} />
            <Text style={styles.closedText} numberOfLines={2}>
              {closed.name}: {t('смена закрылась сама, проверьте время')}
            </Text>
          </Press>
        </Floating>
      )}

      {brush === null && undo !== null && (
        <Floating palette={palette} style={[styles.bar, { bottom: insets.bottom + 14 }]}>
          <Ionicons name="checkmark-circle" size={22} color={palette.good} />
          <Text style={styles.barName} numberOfLines={1}>{undo.label}</Text>
          <Press accessibilityLabel={t('Скрыть')} style={styles.barGhost} onPress={() => setUndo(null)} hitSlop={6}>
            <Ionicons name="close" size={18} color={palette.textSecondary} />
          </Press>
          <Press
            style={styles.barDone}
            disabled={undoing}
            onPress={() => void takeBack()}
          >
            {undoing
              ? <ActivityIndicator color={palette.accentInk} size="small" />
              : <Text style={styles.barDoneText}>{t('Отменить')}</Text>}
          </Press>
        </Floating>
      )}

      {brush === null ? (
        <Press
          style={[styles.pencil, { bottom: insets.bottom + (undo === null ? 22 : 84) }]}
          onPress={() => {
            buzz.touch();
            setUndo(null);
            setPicking(true);
          }}
          accessibilityLabel={t("Закрасить дни сменой или событием")}
        >
          <Ionicons name="pencil" size={22} color={palette.accentInk} />
        </Press>
      ) : (
        <Floating palette={palette} style={[styles.bar, { bottom: insets.bottom + 14 }]}>
          <View style={[styles.barChip, { backgroundColor: brushColour(brush, palette) }]}>
            <Text style={styles.barChipMark}>{brushSymbol(brush) ?? '×'}</Text>
          </View>

          <View style={styles.barText}>
            <Text style={styles.barName} numberOfLines={1}>{brushName(brush)}</Text>
            <Text style={styles.barMeta}>
              {painted === 0 ? t('Выберите дни') : `${painted} ${dayWord(painted)}`}
            </Text>
          </View>

          <Press accessibilityLabel={t('Отменить кисть')} style={styles.barGhost} onPress={clearPaint} hitSlop={6}>
            <Ionicons name="close" size={18} color={palette.textSecondary} />
          </Press>

          <Press
            style={[styles.barDone, painted === 0 && styles.barDoneOff]}
            disabled={painted === 0 || applying}
            onPress={() => void apply()}
          >
            {applying
              ? <ActivityIndicator color={palette.accentInk} size="small" />
              : <Text style={styles.barDoneText}>{t('Готово')}</Text>}
          </Press>
        </Floating>
      )}

      <DayPeek
        date={peeking}
        day={peeking === null ? undefined : byDate.get(peeking)}
        events={events}
        templates={templates}
        palette={palette}
        onWrite={writeDay}
        onOpen={(key) => {
          setPeeking(null);
          router.push(`/day/${key}`);
        }}
        onClose={() => setPeeking(null)}
      />

      <MonthJump
        open={jumping}
        at={month}
        palette={palette}
        reach={{ first: addMonths(anchor, -SPAN), last: addMonths(anchor, SPAN) }}
        onPick={(picked) => {
          setJumping(false);
          goTo(SPAN + monthsBetween(anchor, picked));
        }}
        onClose={() => setJumping(false)}
      />

      <FirstShift
        open={starting}
        palette={palette}
        onDone={(template) => {
          setStarting(false);
          setTemplates([template]);
          // Straight into the pencil with it. The point of the question was
          // never the template — it was the month somebody wants filled in.
          setBrush({ kind: 'shift', template });
          sheet.current?.scrollTo({ y: 0, animated: true });
          buzz.won();
        }}
        onClose={() => setStarting(false)}
      />

      <PaintPicker
        open={picking}
        templates={templates}
        eventTemplates={eventTypes}
        events={events}
        palette={palette}
        money={money}
        onPick={(picked) => {
          setPicking(false);
          chosenAt.current = new Set();
          setChosen(new Set());
          setBrush(picked);
          sheet.current?.scrollTo({ y: 0, animated: true });
          buzz.commit();
        }}
        onClose={() => setPicking(false)}
        onManage={() => {
          setPicking(false);
          setStarting(true);
        }}
      />
    </View>
  );
}

function Stat({
  styles,
  value,
  label,
  extra,
}: {
  styles: ReturnType<typeof makeStyles>;
  value: string;
  label: string;
  extra: string | null;
}) {
  return (
    <View style={styles.stat}>
      <Text style={styles.statValue} numberOfLines={1} adjustsFontSizeToFit>
        {value}
      </Text>
      <Text style={styles.statLabel}>{label}</Text>
      {extra !== null && <Text style={styles.statExtra} numberOfLines={1}>{extra}</Text>}
    </View>
  );
}

/** What one stroke did, in the form that puts it back. */
type Undo =
  | { kind: 'shift'; templateId: number; dates: string[]; label: string }
  | { kind: 'event'; ids: number[]; label: string }
  | {
      kind: 'days';
      before: { key: string; payload: DaySave }[];
      /** Events the eraser took off. */
      events: EventSave[];
      label: string;
    };

const undoFor = (
  brush: Brush,
  keys: string[],
  before: { key: string; payload: DaySave }[],
  wiped: EventSave[],
  answers: unknown[],
  label: string,
): Undo | null => {
  if (brush.kind === 'shift') {
    const dates = struckDates(answers[0], keys);

    return dates.length === 0 ? null : { kind: 'shift', templateId: brush.template.id, dates, label };
  }

  if (brush.kind === 'event') {
    const ids = answers
      .map((answer) => (answer as Partial<Pick<CalendarEvent, 'id'>> | null)?.id)
      .filter((id): id is number => typeof id === 'number');

    return ids.length === 0 ? null : { kind: 'event', ids, label };
  }

  return before.length === 0 && wiped.length === 0
    ? null
    : { kind: 'days', before, events: wiped, label };
};

const writesToUndo = (undo: Undo): Omit<Pending, 'id' | 'at'>[] => {
  if (undo.kind === 'shift') {
    return [{
      method: 'POST',
      path: '/shifter/v1/days/bulk',
      body: { dates: undo.dates, shift_id: undo.templateId, mode: 'remove' },
      days: undo.dates,
      label: undo.label,
    }];
  }

  if (undo.kind === 'event') {
    return undo.ids.map((id) => ({
      method: 'DELETE' as const,
      path: `/shifter/v1/events/${id}`,
      body: null,
      days: [],
      label: undo.label,
    }));
  }

  return [
    ...undo.before.map((entry) => ({
      method: 'PUT' as const,
      path: `/shifter/v1/days/${entry.key}`,
      body: entry.payload,
      days: [entry.key],
      label: undo.label,
    })),
    ...undo.events.map((event) => ({
      method: 'POST' as const,
      path: '/shifter/v1/events',
      body: madeOnce(event, randomUUID),
      days: [],
      label: undo.label,
    })),
  ];
};

const changeWord = (count: number) => {
  const tail = count % 10;
  const teen = count % 100;

  if (teen >= 11 && teen <= 14) return t('изменений');
  if (tail === 1) return t('изменение');
  if (tail >= 2 && tail <= 4) return t('изменения');

  return t('изменений');
};

const dayWord = (count: number) => {
  const tail = count % 10;
  const teen = count % 100;

  if (teen >= 11 && teen <= 14) return t('дней');
  if (tail === 1) return t('день');
  if (tail >= 2 && tail <= 4) return t('дня');

  return t('дней');
};

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    // The tab bar floats over the scroll view, so the last card needs
    // room of its own or it reads as cut off.
    content: { paddingHorizontal: 14, paddingBottom: 96, gap: 12 },
    headerRow: { flexDirection: 'row', alignItems: 'center', gap: 16 },
    headerText: { flex: 1, flexDirection: 'row', alignItems: 'baseline', gap: 7 },
    month: { fontSize: FontSize['4xl'], fontWeight: '800', color: palette.text, letterSpacing: -0.7 },
    year: { fontSize: FontSize.lg, fontWeight: '600', color: palette.textSecondary },
    todayChip: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 4,
      backgroundColor: palette.accentSoft,
      borderRadius: 999,
      paddingHorizontal: 10,
      paddingVertical: 5,
    },
    todayChipText: { color: palette.accent, fontWeight: '700', fontSize: FontSize.sm },

    begin: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 12,
      backgroundColor: palette.accentSoft,
      borderWidth: 1.5,
      borderColor: palette.accent,
      borderRadius: 18,
      paddingHorizontal: 14,
      paddingVertical: 14,
    },
    beginMark: { fontSize: FontSize['3xl'] },
    beginText: { flex: 1, gap: 3 },
    beginTitle: { color: palette.text, fontSize: FontSize.lg, fontWeight: '800', letterSpacing: -0.3 },
    beginBody: { color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 18 },

    stats: {
      flexDirection: 'row',
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 18,
      paddingVertical: 12,
    },
    stat: { flex: 1, alignItems: 'center', gap: 1, paddingHorizontal: 4 },
    statValue: {
      color: palette.text,
      fontSize: FontSize['2xl'],
      fontWeight: '800',
      fontVariant: ['tabular-nums'],
      letterSpacing: -0.4,
    },
    statLabel: {
      color: palette.textSecondary,
      fontSize: FontSize['2xs'],
      fontWeight: '600',
      textTransform: 'uppercase',
      letterSpacing: 0.5,
    },
    statExtra: { color: palette.accent, fontSize: FontSize['2xs'], fontWeight: '600', marginTop: 1 },

    error: { color: palette.danger },

    heldBar: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 8,
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 14,
      paddingHorizontal: 12,
      paddingVertical: 10,
    },
    heldText: { flex: 1, color: palette.textSecondary, fontSize: FontSize.sm },
    heldAction: { color: palette.accent, fontWeight: '700', fontSize: FontSize.sm },
    refusedBar: {
      gap: 8,
      borderWidth: 1,
      borderColor: palette.danger,
      borderRadius: 14,
      paddingHorizontal: 12,
      paddingVertical: 10,
    },
    refusedHead: { flexDirection: 'row', alignItems: 'center', gap: 8 },
    refusedMarks: { flexDirection: 'row', flexWrap: 'wrap', gap: 6 },
    refusedDay: {
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 999,
      paddingHorizontal: 10,
      paddingVertical: 4,
    },
    refusedDayText: { color: palette.text, fontSize: FontSize.sm, fontVariant: ['tabular-nums'] },
    refusedLabel: { color: palette.textSecondary, fontSize: FontSize.sm, paddingVertical: 4 },
    refusedActions: { flexDirection: 'row', justifyContent: 'flex-end', gap: 18 },
    refusedDismiss: { color: palette.textSecondary, fontWeight: '600', fontSize: FontSize.sm },
    refusedText: { flex: 1, color: palette.danger, fontSize: FontSize.sm },

    quickRow: { flexDirection: 'row', justifyContent: 'center', gap: 8, flexWrap: 'wrap' },
    quick: {
      backgroundColor: palette.accentSoft,
      borderRadius: 999,
      paddingHorizontal: 14,
      paddingVertical: 8,
    },
    quickText: { color: palette.accent, fontWeight: '700', fontSize: FontSize.sm },

    preview: {
      flexDirection: 'row',
      alignItems: 'center',
      alignSelf: 'center',
      backgroundColor: palette.backgroundElement,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 18,
      paddingVertical: 12,
      paddingHorizontal: 18,
      gap: 18,
    },
    previewHalf: { alignItems: 'center', gap: 1, minWidth: 78 },
    previewRule: { width: 1, alignSelf: 'stretch', backgroundColor: palette.border },
    previewValue: {
      color: palette.text,
      fontSize: FontSize['3xl'],
      fontWeight: '800',
      fontVariant: ['tabular-nums'],
      letterSpacing: -0.4,
    },
    previewLabel: {
      color: palette.textSecondary,
      fontSize: FontSize['2xs'],
      fontWeight: '600',
      textTransform: 'uppercase',
      letterSpacing: 0.5,
    },
    previewNote: {
      color: palette.textSecondary,
      fontSize: FontSize.sm,
      textAlign: 'center',
      paddingHorizontal: 24,
      lineHeight: 17,
    },
    hint: {
      color: palette.textSecondary,
      fontSize: FontSize.sm,
      textAlign: 'center',
      lineHeight: 17,
      paddingHorizontal: 10,
    },

    week: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 8,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 16,
      paddingHorizontal: 12,
      paddingVertical: 10,
    },
    weekNear: { borderColor: palette.accent },
    weekOver: { borderColor: palette.danger, backgroundColor: `${palette.danger}12` },
    weekText: { flex: 1, color: palette.text, fontSize: FontSize.sm, fontVariant: ['tabular-nums'] },

    liveCard: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 8,
      backgroundColor: palette.accentSoft,
      borderWidth: 1,
      borderColor: palette.accent,
      borderRadius: 16,
      paddingHorizontal: 12,
      paddingVertical: 11,
    },
    liveCardOverdue: { borderColor: palette.danger },
    liveDot: { width: 8, height: 8, borderRadius: 4, backgroundColor: palette.accent },
    liveText: { color: palette.text, fontWeight: '600', flex: 1, fontSize: FontSize.md },
    startButton: {
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'center',
      gap: 8,
      backgroundColor: palette.accent,
      borderRadius: 16,
      paddingVertical: 14,
    },
    startText: { color: palette.accentInk, fontWeight: '700', fontSize: FontSize.base },

    pencil: {
      position: 'absolute',
      right: 18,
      width: 56,
      height: 56,
      borderRadius: 28,
      backgroundColor: palette.accent,
      alignItems: 'center',
      justifyContent: 'center',
      shadowColor: '#000',
      shadowOpacity: 0.25,
      shadowRadius: 10,
      shadowOffset: { width: 0, height: 4 },
      elevation: 6,
    },
    bar: {
      position: 'absolute',
      left: 12,
      right: 12,
      flexDirection: 'row',
      alignItems: 'center',
      gap: 10,
      paddingHorizontal: 10,
      paddingVertical: 9,
    },
    barChip: { width: 36, height: 36, borderRadius: 12, alignItems: 'center', justifyContent: 'center' },
    barChipMark: { fontSize: FontSize.xl, color: '#fff' },
    barText: { flex: 1, gap: 1 },
    barName: { flex: 1, color: palette.text, fontSize: FontSize.base, fontWeight: '700' },
    barMeta: { color: palette.textSecondary, fontSize: FontSize.xs },
    barGhost: { padding: 6 },
    barDone: {
      backgroundColor: palette.accent,
      borderRadius: 14,
      paddingHorizontal: 18,
      paddingVertical: 10,
      minWidth: 92,
      alignItems: 'center',
    },
    barDoneOff: { opacity: 0.4 },
    closedNote: { flex: 1, flexDirection: 'row', alignItems: 'center', gap: 9, paddingHorizontal: 4 },
    closedText: { flex: 1, color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 17 },
    barDoneText: { color: palette.accentInk, fontWeight: '800', fontSize: FontSize.md },
  });
