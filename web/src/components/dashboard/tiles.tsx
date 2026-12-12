'use client';

import Link from 'next/link';

import { useEffect, useMemo, useRef, useState } from 'react';

import { calendarApi } from '@/lib/api/calendar';
import { fromKey, keyOf, monthBounds, shiftDays, todayKey } from '@/lib/calendar/calendar-date';
import { forecastFor, forecastOfRange } from '@/lib/calendar/forecast';
import { bestDay } from '@/lib/calendar/insights';
import { CalendarDayData, DaysResponse, Goal, Reconciliation, ShiftTemplate } from '@/lib/calendar/models';
import { earnedInRange, sumEarned } from '@/lib/calendar/earned';
import { goalOver } from '@/lib/goals/goal-target';
import { stagger } from '@/lib/fx';
import { useEscape } from '@/lib/a11y';
import { useI18n } from '@/lib/i18n';
import { useDiscard } from '@/lib/live/arm';
import {
  finishLiveShift,
  formatElapsed,
  liveTick,
  startLiveShift,
  useLive,
} from '@/lib/live/live-shift';
import { useMoney } from '@/lib/settings/money';
import { useSettings } from '@/lib/settings/store';
import { useCalendar } from '@/lib/store/calendar';
import { CountUp, Money } from '@/components/ui/bits';
import { FlowMoney } from '@/components/ui/flow';
import { Icon } from '@/components/ui/icon';
import { useMono } from '@/lib/mono/store';
import { markOf, fromMinor } from '@/lib/mono/mono';

import { NARROW_QUERY, TILE_IDS, TileId, tileOrder } from './tile-set';

export { TILE_IDS, type TileId } from './tile-set';

/** The command-centre strip over the calendar: this month at a glance, one fact per tile. */

/** Where a tile leads: every fact opens the page that explains it. */
const TILE_LINKS: Partial<Record<TileId, string>> = {
  pace: '/stats',
  goal: '/stats',
  payday: '/payouts',
  bank: '/bank',
  streak: '/wrapped',
  best: '/report',
  hours: '/report',
  tips: '/stats',
  heat: '/wrapped',
  hourly: '/stats',
  nights: '/stats',
  overtime: '/report',
  planned: '/payouts',
  places: '/report',
  weekday: '/stats',
  deductions: '/payslip',
  week: '/schedule',
  guests: '/stats',
  rest: '/stats',
};

const TILE_NAMES: Record<TileId, string> = {
  today: 'Today',
  pace: 'Heading for',
  goal: 'Goal',
  payday: 'Next money',
  bank: 'Bank',
  streak: 'Streak',
  best: 'Best day',
  hours: 'Hours',
  tips: 'Tips',
  heat: 'Twelve weeks',
  hourly: 'Your hour',
  nights: 'Night hours',
  overtime: 'Overtime',
  planned: 'Still to come',
  places: 'Where it comes from',
  weekday: 'Best weekday',
  deductions: 'Taken off',
  week: 'This week',
  guests: 'Guests served',
  rest: 'Shortest rest',
};

/** Whether the strip is on a phone, asked once at mount and again when the width crosses the line. The shell draws nothing before the browser has it, so the first answer is already the real one. */
function useNarrow(): boolean {
  const [narrow, setNarrow] = useState(() => typeof matchMedia === 'function' && matchMedia(NARROW_QUERY).matches);

  useEffect(() => {
    if (typeof matchMedia !== 'function') return;

    const query = matchMedia(NARROW_QUERY);
    const changed = () => setNarrow(query.matches);

    query.addEventListener('change', changed);

    return () => query.removeEventListener('change', changed);
  }, []);

  return narrow;
}

/** The grid every strip and its placeholder share, so one gives way to the other without the page moving. */
const STRIP_GRID =
  'grid grid-cols-2 gap-2 sm:grid-cols-3 lg:grid-cols-4 xl:[grid-template-columns:repeat(auto-fit,minmax(9.5rem,1fr))]';

/**
 * The strip's shape while what fills it is on the way: the heading's line and
 * as many tiles as a strip with work in it shows at this width. The calendar
 * draws it before it knows whether the account is new, so the grid below sits
 * where it will stay.
 */
export function TileStripSkeleton() {
  const { t } = useI18n();
  const tiles = useSettings((state) => state.settings.dashboardTiles);
  const narrow = useNarrow();
  const count = Math.max(1, tileOrder(tiles, narrow, true).length);

  return (
    <section aria-label={t('Overview')} aria-busy="true" data-testid="tiles-loading">
      <div className="mb-1.5 flex h-8 items-center">
        <span className="skeleton block h-3 w-24" aria-hidden />
      </div>
      <div className={STRIP_GRID} aria-hidden>
        {Array.from({ length: count }, (_, index) => (
          // The lines a tile is made of, unseen, so the placeholder is as tall as a
          // tile with a hint and a comparison under its figure.
          <div key={index} className="tile skeleton">
            <span className="tile-label invisible">&nbsp;</span>
            <span className="tile-value invisible">&nbsp;</span>
            <span className="field-hint invisible">&nbsp;</span>
            <span className="field-hint invisible">&nbsp;</span>
          </div>
        ))}
      </div>
    </section>
  );
}

export function TileStrip() {
  const { t } = useI18n();
  const tiles = useSettings((state) => state.settings.dashboardTiles);
  const update = useSettings((state) => state.update);
  const storeDays = useCalendar((state) => state.days);
  const templates = useCalendar((state) => state.templates);
  const saving = useCalendar((state) => state.saving);
  // The calendar already reads this month's totals when it shows this month
  // by month; the strip takes them from there rather than reading them again.
  const storeSummary = useCalendar((state) => state.summary);
  // The dates the totals were read for, not the period on screen: that one
  // changes before its read answers.
  const storeHasMonth = useCalendar((state) => {
    const range = state.summaryStatus === 'ready' ? state.summaryFor : null;
    const bounds = monthBounds(todayKey());

    return range !== null && range.from === bounds.from && range.to === bounds.to;
  });

  const [windowDays, setWindowDays] = useState<CalendarDayData[]>([]);
  /** Whether the window has been read once. Until it has, nobody knows which tiles are empty, and the default strip waits rather than show twenty and take fourteen back. */
  const [windowRead, setWindowRead] = useState(false);
  const narrow = useNarrow();
  // The month's own response, for the money its days do not carry (a wage
  // and overtime) and its leave: the forecast is read off the whole of it.
  const [monthRange, setMonthRange] = useState<DaysResponse | null>(null);
  const [goals, setGoals] = useState<Goal[]>([]);
  const [schedule, setSchedule] = useState<Reconciliation | null>(null);
  const [customising, setCustomising] = useState(false);
  useEscape(customising, () => setCustomising(false));

  const today = todayKey();
  const bounds = monthBounds(today);
  // Twelve weeks back and the month ahead: a worked day anywhere in them is
  // enough for the zeros to have become figures.
  const worked = windowDays.some((day) => day.shifts.some((entry) => entry.worked));
  const order = tileOrder(tiles, narrow, worked);
  // What the picker switches from: the whole default for this width, so a
  // switch flipped before the first worked day does not freeze the short set
  // and keep the other tiles away for good.
  const base = tileOrder(tiles, narrow, true);
  const paceShown = base.includes('pace');

  // The tiles' own window: six weeks back for streaks, the month for totals.
  // Re-fetched after every save, debounced so a burst of painting is one call.
  useEffect(() => {
    const handle = setTimeout(() => {
      void calendarApi
        .days(shiftDays(bounds.from, -84), bounds.to)
        .then((response) => {
          setWindowDays(response.days);
          setWindowRead(true);
        })
        // Unread for good: the strip shows what it can rather than nothing.
        .catch(() => setWindowRead(true));
    }, 400);

    return () => clearTimeout(handle);
    // After a save, not on the clock: the month the bounds name turns once a
    // month, and that read waits for the next save or the next visit.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [storeDays, saving]);

  // Only where the forecast is on the strip: one more read of the month is
  // not worth making for a tile nobody chose. Asked again when the tile is
  // put on the strip too: read only after a save, a tile switched on later
  // forecast from the days alone, without the wage, and disagreed with the
  // statistics and the day's summary until something was saved.
  useEffect(() => {
    if (!paceShown || storeHasMonth) return;

    const handle = setTimeout(() => {
      void calendarApi
        .days(bounds.from, bounds.to)
        .then(setMonthRange)
        .catch(() => undefined);
    }, 400);

    return () => clearTimeout(handle);
    // As above: the bounds follow the clock, and the read follows the saves.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [storeDays, saving, paceShown, storeHasMonth]);

  useEffect(() => {
    void calendarApi.goals().then(setGoals).catch(() => setGoals([]));
    void calendarApi
      .schedule(shiftDays(today, -31), shiftDays(today, 62))
      .then(setSchedule)
      .catch(() => setSchedule(null));
    // Once a visit: `today` turns at midnight, and the goals and the schedule
    // around it are read again on the next one.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const monthDays = useMemo(
    () => windowDays.filter((day) => day.date >= bounds.from && day.date <= bounds.to),
    [windowDays, bounds.from, bounds.to],
  );

  const visible = order;
  const monthTotals = storeHasMonth ? storeSummary : monthRange;

  if (visible.length === 0 && !customising) return null;
  if (tiles == null && !windowRead) return <TileStripSkeleton />;

  return (
    <section aria-label={t('Overview')} data-tour="tiles">
      {/* The customiser rides the section's own header: hanging under the
          grid it left a stray gap and read as a stranded control. */}
      <div className="mb-1.5 flex items-center justify-between gap-2">
        <h2 className="text-[0.72rem] font-semibold uppercase tracking-wide text-faint">{t('Overview')}</h2>
        <div className="relative">
          <button
            type="button"
            className="btn btn-quiet btn-sm text-muted"
            onClick={() => setCustomising((open) => !open)}
          >
            <Icon name="sliders" size={13} />
            {t('Tiles')}
          </button>
          {customising && <TilePicker order={base} setCustomising={setCustomising} />}
        </div>
      </div>

      <div className={STRIP_GRID}>
        {visible.map((id, index) => {
          const body = (
            <Tile
              id={id}
              monthDays={monthDays}
              monthRange={monthTotals}
              window={windowDays}
              goals={goals}
              schedule={schedule}
              templates={templates}
            />
          );
          const href = TILE_LINKS[id];

          return href === undefined ? (
            <div key={id} className="tile glow tilt reveal" style={stagger(index)}>
              {body}
            </div>
          ) : (
            <Link key={id} href={href} className="tile glow tilt reveal" style={stagger(index)}>
              {body}
            </Link>
          );
        })}
      </div>

    </section>
  );
}

/** The tile drawer: which tiles show, and in what order. */
function TilePicker({
  order,
  setCustomising,
}: {
  order: TileId[];
  setCustomising: (open: boolean) => void;
}) {
  const { t } = useI18n();
  const update = useSettings((state) => state.update);

  return (
    <>
              <div className="fixed inset-0 z-40" onClick={() => setCustomising(false)} />
              <div className="card absolute right-0 z-50 mt-1 w-60 p-2 shadow-(--shadow-lg)">
                {TILE_IDS.map((id) => {
                  const at = order.indexOf(id);
                  const on = at !== -1;

                  const move = (delta: number) => {
                    const next = [...order];
                    const to = at + delta;

                    if (to < 0 || to >= next.length) return;

                    next.splice(to, 0, ...next.splice(at, 1));
                    update('dashboardTiles', next);
                  };

                  return (
                    <div key={id} className="flex items-center gap-1.5 rounded-(--radius) px-1.5 py-1 hover:bg-surface-2">
                      <button
                        type="button"
                        role="switch"
                        aria-checked={on}
                        // A switch with a state and no name: «переключатель,
                        // включён» and nothing about what it switches.
                        aria-label={t(TILE_NAMES[id])}
                        className={`h-4 w-7 flex-none rounded-full transition-colors ${on ? 'bg-(--accent)' : 'bg-surface-2 border border-border'}`}
                        onClick={() =>
                          update(
                            'dashboardTiles',
                            on ? order.filter((item) => item !== id) : [...order, id],
                          )
                        }
                      >
                        <span
                          className={`block h-3 w-3 rounded-full bg-white shadow transition-transform ${on ? 'translate-x-3.5' : 'translate-x-0.5'}`}
                        />
                      </button>
                      <span className="flex-1 text-[0.85rem]">{t(TILE_NAMES[id])}</span>
                      {on && (
                        <span className="flex gap-0.5">
                          <button type="button" className="btn btn-quiet btn-sm !px-1" aria-label={t('Up')} onClick={() => move(-1)}>
                            ↑
                          </button>
                          <button type="button" className="btn btn-quiet btn-sm !px-1" aria-label={t('Down')} onClick={() => move(1)}>
                            ↓
                          </button>
                        </span>
                      )}
                    </div>
                  );
                })}
              </div>
    </>
  );
}

function Tile(props: {
  id: TileId;
  monthDays: CalendarDayData[];
  monthRange: DaysResponse | null;
  window: CalendarDayData[];
  goals: Goal[];
  schedule: Reconciliation | null;
  templates: ShiftTemplate[];
}) {
  switch (props.id) {
    case 'today':
      return <TodayTile window={props.window} templates={props.templates} />;
    case 'pace':
      return <PaceTile monthDays={props.monthDays} monthRange={props.monthRange} />;
    case 'goal':
      return <GoalTile monthDays={props.monthDays} goals={props.goals} />;
    case 'payday':
      return <PaydayTile schedule={props.schedule} />;
    case 'bank':
      return <BankTile />;
    case 'streak':
      return <StreakTile window={props.window} />;
    case 'best':
      return <BestTile monthDays={props.monthDays} />;
    case 'hours':
      return <HoursTile monthDays={props.monthDays} />;
    case 'tips':
      return <TipsTile monthDays={props.monthDays} />;
    case 'heat':
      return <HeatTile window={props.window} />;
    case 'hourly':
      return <HourlyTile monthDays={props.monthDays} />;
    case 'nights':
      return <NightsTile monthDays={props.monthDays} />;
    case 'overtime':
      return <OvertimeTile monthDays={props.monthDays} />;
    case 'planned':
      return <PlannedTile monthDays={props.monthDays} />;
    case 'places':
      return <PlacesTile monthDays={props.monthDays} />;
    case 'weekday':
      return <WeekdayTile monthDays={props.monthDays} />;
    case 'deductions':
      return <DeductionsTile monthDays={props.monthDays} />;
    case 'week':
      return <WeekTile window={props.window} />;
    case 'guests':
      return <GuestsTile monthDays={props.monthDays} />;
    case 'rest':
      return <RestTile window={props.window} />;
  }
}

/** The card's balance on the strip — the bank's one number a morning glance wants. */
function BankTile() {
  const { t } = useI18n();
  const token = useMono((state) => state.token);
  const client = useMono((state) => state.client);
  const accountId = useMono((state) => state.accountId);
  const items = useMono((state) => state.items);
  const hydrate = useMono((state) => state.hydrate);

  useEffect(() => {
    hydrate();
  }, [hydrate]);

  if (token === null || token === undefined) {
    return (
      <>
        <Label icon="coins">{t('Bank')}</Label>
        {/* «Подключить выписку» is one word too many for a tile: «Подключить» alone is 125 pixels against 119 of box… */}
        <span className="tile-value !text-[0.95rem] !font-semibold text-muted">
          {t('Connect')} →
        </span>
        <span className="field-hint">{t('The statement stays in this browser')}</span>
      </>
    );
  }

  const account = (client?.accounts ?? []).find((entry) => entry.id === accountId);
  const balance = account === undefined ? null : fromMinor(account.balance - account.creditLimit);

  const monthStart = new Date();

  monthStart.setDate(1);
  monthStart.setHours(0, 0, 0, 0);

  const since = monthStart.getTime() / 1000;
  const spent = items
    .filter((item) => item.time >= since && item.amount < 0 && !item.hold)
    .reduce((sum, item) => sum + fromMinor(-item.amount), 0);

  return (
    <>
      <Label icon="coins">{t('Bank')}</Label>
      <span className="tile-value">
        {balance !== null && account !== undefined ? (
          <FlowMoney value={Math.round(balance)} mark={markOf(account.currencyCode)} />
        ) : (
          '—'
        )}
      </span>
      <span className="field-hint tabular">
        −<Money value={Math.round(spent)} /> {t('this month')}
      </span>
    </>
  );
}

/** What an hour of this month actually paid — the figure people quote. */
function HourlyTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t, hrs } = useI18n();
  const hours = monthDays.reduce((sum, day) => sum + day.hours, 0);
  // The month as the server adds it up, wage and overtime in it: the same
  // figure over the same hours as «Per hour» beside the calendar and the
  // day's summary, so the three say one number.
  const earned = sumEarned(monthDays);

  return (
    <>
      <Label icon="clock">{t('Your hour')}</Label>
      {/* A whole hour before quoting one: a shift closed after fifty seconds divided the month by a fraction and read… */}
      <span className="tile-value">
        {hours >= 1 ? <FlowMoney value={Math.round(earned / hours)} /> : '—'}
      </span>
      <span className="field-hint">
        {hours >= 1 ? `${hrs(hours)} ${t('h this month')}` : t('No hours yet')}
      </span>
    </>
  );
}

/** Hours worked after ten in the evening: the ones that cost sleep. */
function NightsTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t } = useI18n();
  const nights = monthDays.reduce(
    (sum, day) =>
      sum
      + day.shifts
        .filter((entry) => entry.worked && Number(entry.end_time.slice(0, 2)) <= 6)
        .reduce((hours, entry) => hours + entry.hours, 0),
    0,
  );
  const hours = monthDays.reduce((sum, day) => sum + day.hours, 0);

  return (
    <>
      <Label icon="moon">{t('Night hours')}</Label>
      <span className="tile-value">
        <CountUp value={nights} format={(value) => `${Math.round(value)}`} />
      </span>
      <span className="field-hint">
        {/* A share of a fraction of an hour is not a share: «0 ночных часов»
            sat over «100% от всех часов» after one fifty-second shift. */}
        {hours >= 1 ? `${Math.round((nights / hours) * 100)}% ${t('of all hours')}` : t('this month')}
      </span>
    </>
  );
}

/** Hours past the week's agreed ceiling, where a place sets one. */
function OvertimeTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t } = useI18n();
  // Weeks that ran past forty hours, counted from the days themselves: the
  // server prices the premium, this only says how much time it was.
  const byWeek = new Map<number, number>();

  for (const day of monthDays) {
    const at = fromKey(day.date);
    const week = Math.floor((at.getTime() - new Date(at.getFullYear(), 0, 1).getTime()) / (7 * 86_400_000));

    byWeek.set(week, (byWeek.get(week) ?? 0) + day.hours);
  }

  const over = [...byWeek.values()].reduce((sum, hours) => sum + Math.max(0, hours - 40), 0);

  return (
    <>
      <Label icon="spark">{t('Overtime')}</Label>
      <span className={`tile-value ${over > 0 ? 'text-warn-read' : ''}`}>
        <CountUp value={over} format={(value) => `${Math.round(value)}`} />
      </span>
      <span className="field-hint">
        {over > 0 ? t('hours past forty a week') : t('nothing past forty a week')}
      </span>
    </>
  );
}

/** Shifts already on the calendar but not yet worked. */
function PlannedTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t, n } = useI18n();
  const today = todayKey();
  const ahead = monthDays.filter(
    (day) => day.date > today && day.shifts.some((entry) => !entry.worked),
  );
  const money = ahead.reduce((sum, day) => sum + day.planned, 0);

  return (
    <>
      <Label icon="calendar">{t('Still to come')}</Label>
      <span className="tile-value">
        {money > 0 ? <FlowMoney value={Math.round(money)} /> : '—'}
      </span>
      <span className="field-hint">
        {ahead.length > 0 ? `${n(ahead.length, 'shifts')} ${t('ahead')}` : t('Nothing planned yet')}
      </span>
    </>
  );
}

/** Which place pays most of this month's money. */
function PlacesTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t } = useI18n();
  const byPlace = new Map<string, number>();

  for (const day of monthDays) {
    for (const entry of day.shifts) {
      if (!entry.worked) continue;

      byPlace.set(entry.name, (byPlace.get(entry.name) ?? 0) + entry.earned);
    }
  }

  const ranked = [...byPlace.entries()].sort((one, two) => two[1] - one[1]);
  const top = ranked[0];
  const total = ranked.reduce((sum, [, value]) => sum + value, 0);

  return (
    <>
      <Label icon="business">{t('Where it comes from')}</Label>
      <span className="tile-value truncate !text-[1.15rem]">{top?.[0] ?? '—'}</span>
      <span className="field-hint">
        {top !== undefined && total > 0
          ? `${Math.round((top[1] / total) * 100)}% ${t('of the month')}`
          : t('this month')}
      </span>
    </>
  );
}

/** The weekday that pays best per shift — the one worth asking for. */
function WeekdayTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t } = useI18n();
  const names = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
  const byDay = new Map<number, { total: number; count: number }>();

  for (const day of monthDays) {
    if (!day.shifts.some((entry) => entry.worked)) continue;

    const weekday = fromKey(day.date).getDay();
    const bucket = byDay.get(weekday) ?? { total: 0, count: 0 };

    bucket.total += day.earned;
    bucket.count += 1;
    byDay.set(weekday, bucket);
  }

  // A day that cost more in deductions than it paid is not the best day of anybody's week.
  const best = [...byDay.entries()]
    .map(([weekday, bucket]) => ({ weekday, average: bucket.total / bucket.count }))
    .filter((entry) => entry.average > 0)
    .sort((one, two) => two.average - one.average)[0];

  return (
    <>
      <Label icon="chart">{t('Best weekday')}</Label>
      <span className="tile-value">{best === undefined ? '—' : t(names[best.weekday])}</span>
      <span className="field-hint">
        {best === undefined ? t('this month') : <><Money value={Math.round(best.average)} /> {t('a shift')}</>}
      </span>
    </>
  );
}

/** Fines, breakages and meals: money that left before it arrived. */
function DeductionsTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t, n } = useI18n();
  const taken = monthDays.reduce((sum, day) => sum + day.deductions, 0);
  const days = monthDays.filter((day) => day.deductions > 0).length;

  return (
    <>
      <Label icon="alert">{t('Taken off')}</Label>
      <span className={`tile-value ${taken > 0 ? 'text-danger-read' : ''}`}>
        {taken > 0 ? <FlowMoney value={Math.round(taken)} /> : '—'}
      </span>
      <span className="field-hint">
        {/* «1 дней» — the count and the noun have to bend together. */}
        {days > 0 ? `${n(days, 'days')} ${t('this month')}` : t('nothing withheld')}
      </span>
    </>
  );
}

/** The seven days somebody is actually inside right now. */
function WeekTile({ window }: { window: CalendarDayData[] }) {
  const { t, hrs } = useI18n();
  const today = fromKey(todayKey());
  const monday = new Date(today);

  monday.setDate(today.getDate() - ((today.getDay() + 6) % 7));

  const from = keyOf(monday);
  const to = keyOf(new Date(monday.getTime() + 6 * 86_400_000));
  const inside = window.filter((day) => day.date >= from && day.date <= to);
  const hours = inside.reduce((sum, day) => sum + day.hours, 0);
  // What the calendar says the week came to, its overtime and its share of a
  // wage in it, not the days' own money alone.
  const earned = sumEarned(inside);

  return (
    <>
      <Label icon="calendar">{t('This week')}</Label>
      <span className="tile-value">
        <FlowMoney value={Math.round(earned)} />
      </span>
      <span className="field-hint">{hrs(hours)} {t('h so far')}</span>
    </>
  );
}

/** How many people went through the room, where anybody counted. */
function GuestsTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t } = useI18n();
  const counted = monthDays.flatMap((day) => day.shifts.filter((entry) => entry.guests !== null));
  const guests = counted.reduce((sum, entry) => sum + (entry.guests ?? 0), 0);
  const tips = monthDays.reduce((sum, day) => sum + (day.tips ?? 0) + (day.tips_cash ?? 0), 0);

  return (
    <>
      <Label icon="users">{t('Guests served')}</Label>
      {/* «0» is an answer, and it is the wrong one here. */}
      <span className="tile-value">
        {counted.length === 0
          ? <span className="text-faint">·</span>
          : <CountUp value={guests} format={(value) => `${Math.round(value)}`} />}
      </span>
      <span className="field-hint">
        {counted.length === 0
          ? t('nobody counted the room this month')
          : guests > 0 && tips > 0
            ? <><Money value={Math.round((tips / guests) * 100) / 100} /> {t('a guest in tips')}</>
            : t('where anybody counted')}
      </span>
    </>
  );
}

/** The shortest gap between leaving and coming back this fortnight. */
function RestTile({ window }: { window: CalendarDayData[] }) {
  const { t } = useI18n();
  const spans: { start: number; end: number }[] = [];

  for (const day of window) {
    for (const entry of day.shifts) {
      if (!entry.worked) continue;

      const start = new Date(`${day.date}T${entry.actual_start ?? entry.start_time}:00`).getTime();
      let end = new Date(`${day.date}T${entry.actual_end ?? entry.end_time}:00`).getTime();

      if (end <= start) end += 86_400_000;

      spans.push({ start, end });
    }
  }

  spans.sort((one, two) => one.start - two.start);

  let shortest: number | null = null;

  for (let index = 1; index < spans.length; index += 1) {
    const gap = (spans[index].start - spans[index - 1].end) / 3_600_000;

    if (gap >= 0 && (shortest === null || gap < shortest)) shortest = gap;
  }

  return (
    <>
      <Label icon="moon">{t('Shortest rest')}</Label>
      <span className={`tile-value ${shortest !== null && shortest < 11 ? 'text-warn-read' : ''}`}>
        {shortest === null ? '—' : `${Math.round(shortest)} ${t('h')}`}
      </span>
      <span className="field-hint">
        {shortest === null ? t('nothing to compare yet') : t('between two shifts')}
      </span>
    </>
  );
}

function Label({ icon, children }: { icon: string; children: React.ReactNode }) {
  return (
    <span className="tile-label">
      <Icon name={icon} size={12} />
      {children}
    </span>
  );
}

/** Today's shift: idle, startable, live and ticking, or a day off. */
function TodayTile({ window, templates }: { window: CalendarDayData[]; templates: ShiftTemplate[] }) {
  const { t, n } = useI18n();
  const live = useLive((state) => state.live);
  const events = useCalendar((state) => state.events);
  const today = todayKey();
  const day = window.find((item) => item.date === today);
  const event = events.find((item) => item.start_date <= today && item.end_date >= today);
  const planned = day?.shifts.find((entry) => !entry.worked);
  const worked = day?.shifts.find((entry) => entry.worked);
  const template = templates.find((item) => item.id === (live?.shiftId ?? planned?.shift_id));

  const [, force] = useState(0);
  const discard = useDiscard();

  useEffect(() => {
    if (live === null) return;

    const handle = setInterval(() => force((n) => n + 1), 1000);

    return () => clearInterval(handle);
  }, [live]);

  if (live !== null && template !== undefined) {
    const tick = liveTick(template, live, Date.now());

    return (
      <>
        <Label icon="spark">{t('On shift')}</Label>
        <span className="tile-value text-good-read">
          {tick.earned === null ? formatElapsed(tick.elapsed) : <FlowMoney value={tick.earned} />}
        </span>
        <span className={`field-hint flex items-center gap-1.5 ${discard.armed ? 'text-danger-read' : ''}`}>
          {discard.armed ? <Icon name="close" size={11} /> : <span className="live-dot" />}
          {/* The counter is the rate times the clock, and the recorded day will also carry the night premium, the overtime… */}
          {discard.armed
            ? t('Press again to discard')
            : tick.earned === null
              ? template.name
              : `${formatElapsed(tick.elapsed)} · ${t('at the rate')}`}
        </span>
        <span className="mt-auto flex gap-1">
          <button
            type="button"
            className="btn btn-primary btn-sm min-w-0 flex-1 truncate"
            onClick={() => void finishLiveShift(template)}
          >
            {t('Finish')}
          </button>
          {/* Discarding a running shift used to be one press away from the button that banks it. */}
          <button
            type="button"
            className={`btn btn-sm flex-none !px-2 ${discard.armed ? 'btn-armed' : 'btn-quiet'}`}
            aria-label={t('Discard shift')}
            title={t(discard.armed ? 'Press again to discard' : 'Discard shift')}
            onClick={discard.press}
          >
            ✕
          </button>
        </span>
      </>
    );
  }

  if (planned !== undefined) {
    return (
      <>
        <Label icon="spark">{t('Today')}</Label>
        <span className="tile-value truncate" title={planned.name}>{planned.name}</span>
        <span className="field-hint">
          {planned.start_time}–{planned.end_time}
        </span>
        {template !== undefined && !planned.needs_cover && (
          <button
            type="button"
            className="btn btn-primary btn-sm mt-auto"
            onClick={() => startLiveShift(template)}
          >
            {t('Start shift')}
          </button>
        )}
      </>
    );
  }

  if (worked !== undefined) {
    return (
      <>
        <Label icon="spark">{t('Today')}</Label>
        <span className="tile-value"><FlowMoney value={day?.earned ?? 0} /></span>
        <span className="field-hint truncate" title={worked.name}>{worked.name}</span>
      </>
    );
  }

  // A day off used to be an em dash.
  const next = window
    .filter((item) => item.date > today && item.shifts.length > 0)
    .sort((a, b) => a.date.localeCompare(b.date))[0];

  const away = next === undefined ? null : Math.round((fromKey(next.date).getTime() - fromKey(today).getTime()) / 86_400_000);

  // The big word says what today is, which is what the tile is for.
  return (
    <>
      <Label icon="spark">{t('Today')}</Label>
      <span className="tile-value truncate">
        {event === undefined ? t('Day off') : `${event.symbol ?? ''} ${event.name}`.trim()}
      </span>
      <span className="field-hint truncate">
        {next === undefined || away === null
          ? t('Nothing ahead')
          : `${away === 1 ? t('Tomorrow') : `${t('In')} ${n(away, 'days')}`}: ${next.shifts[0].name}, ${next.shifts[0].start_time}`}
      </span>
    </>
  );
}

function PaceTile({ monthDays, monthRange }: { monthDays: CalendarDayData[]; monthRange: DaysResponse | null }) {
  const { t } = useI18n();
  const { format } = useMoney();
  const bounds = monthBounds(todayKey());
  // The day's summary and the statistics project the month by this same rule
  // from the same response, so «Heading for» is the sum they say. Until the
  // month has been read, its days alone.
  const forecast =
    monthRange === null
      ? forecastFor(monthDays, bounds.from, bounds.to)
      : forecastOfRange(monthRange, bounds.from, bounds.to);

  // The month so far as a tiny cumulative line under the number.
  const spark = useMemo(() => {
    const sorted = [...monthDays].filter((day) => day.date <= todayKey()).sort((a, b) => a.date.localeCompare(b.date));

    let running = 0;
    const values = sorted.map((day) => (running += earnedInRange(day)));
    const peak = Math.max(1, ...values);

    return values.map((value, index) => `${(index / Math.max(1, values.length - 1)) * 100},${24 - (value / peak) * 22}`).join(' ');
  }, [monthDays]);

  return (
    <>
      <Label icon="chart">{t('Heading for')}</Label>
      <span className="tile-value">
        {/* An estimate, so in whole money, and every frame of the count on the way to it too. */}
        <CountUp value={Math.round(forecast.projected)} format={(value) => format(Math.round(value))} />
      </span>
      <span className="field-hint">
        <Money value={forecast.earnedSoFar} /> {t('so far')}
      </span>
      {spark.length > 0 && (
        <svg viewBox="0 0 100 26" preserveAspectRatio="none" className="fade-in mt-auto h-6 w-full" aria-hidden="true">
          <polyline points={spark} fill="none" stroke="var(--accent)" strokeWidth="2" vectorEffect="non-scaling-stroke" opacity="0.8" />
        </svg>
      )}
    </>
  );
}

function GoalTile({ monthDays, goals }: { monthDays: CalendarDayData[]; goals: Goal[] }) {
  const { t } = useI18n();
  const bounds = monthBounds(todayKey());
  const active = goalOver(goals, bounds.from, bounds.to);
  // The month's total as the server reckons it, the figure the «goal
  // reached» push is sent on: the days with their overtime and their share of
  // a wage, not the days' own money alone.
  const earned = sumEarned(monthDays);

  if (active === null) {
    // The audit called the dash a dead tile. The tile already links to
    // statistics — let it say so instead of shrugging.
    return (
      <>
        <Label icon="target">{t('Goal')}</Label>
        <span className="mt-1 text-[0.86rem] font-semibold text-(--accent-read)">{t('Set one in statistics')} →</span>
        <span className="field-hint">{t('The period fills this meter.')}</span>
      </>
    );
  }

  /* Two readings, and the solid one is always the banked one. */
  const ahead = monthDays.reduce((sum, day) => sum + day.planned, 0);
  const share = Math.min(1, earned / active.target);
  const withPlan = Math.min(1, (earned + ahead) / active.target);

  return (
    <>
      <Label icon="target">{t('Goal')}</Label>
      <span className="tile-value block">{Math.round(share * 100)}%</span>
      <span className="goal-bar block" aria-hidden>
        {ahead > 0 && <i className="booked" style={{ width: `${withPlan * 100}%` }} />}
        <i className="banked" style={{ width: `${share * 100}%` }} />
      </span>
      <span className="field-hint block">
        <Money value={earned} /> {t('of')} <Money value={active.target} />
      </span>
      {ahead > 0 && (
        <span className="field-hint block">
          {t('booked')} {Math.round(withPlan * 100)}%
        </span>
      )}
    </>
  );
}

function PaydayTile({ schedule }: { schedule: Reconciliation | null }) {
  const { t } = useI18n();
  const today = todayKey();

  const next = useMemo(() => {
    const ahead = (schedule?.periods ?? [])
      .filter((row) => row.paid === 0 && row.due_on >= today && row.expected > 0)
      .sort((a, b) => a.due_on.localeCompare(b.due_on));

    if (ahead.length === 0) return null;

    const sameDay = ahead.filter((row) => row.due_on === ahead[0].due_on);
    const days = Math.round(
      (new Date(`${ahead[0].due_on}T00:00:00`).getTime() - new Date(`${today}T00:00:00`).getTime()) / 86_400_000,
    );

    return { days, amount: sameDay.reduce((sum, row) => sum + row.expected, 0) };
  }, [schedule, today]);

  return (
    <>
      <Label icon="wallet">{t('Next money')}</Label>
      <span className="tile-value">{next === null ? '—' : <CountUp value={next.amount} />}</span>
      <span className="field-hint">
        {next === null
          ? t('Nothing due yet')
          : next.days === 0
            ? t('lands today')
            : `${t('in')} ${next.days} ${t('d.')}`}
      </span>
    </>
  );
}

function StreakTile({ window }: { window: CalendarDayData[] }) {
  const { t } = useI18n();
  const byDate = new Map(window.map((day) => [day.date, day]));
  const today = todayKey();

  const workedOn = (key: string) => byDate.get(key)?.shifts.some((entry) => entry.worked) === true;

  let run = 0;
  let cursor = workedOn(today) ? today : shiftDays(today, -1);

  while (workedOn(cursor)) {
    run += 1;
    cursor = shiftDays(cursor, -1);
  }

  // The best run inside the loaded window, so the current one has a target.
  let record = 0;
  let current = 0;

  for (const day of [...window].sort((a, b) => a.date.localeCompare(b.date))) {
    if (!day.shifts.some((entry) => entry.worked)) continue;

    current = record === 0 || workedOn(shiftDays(day.date, -1)) ? current + 1 : 1;
    record = Math.max(record, current);
  }

  return (
    <>
      <Label icon="flame">{t('Streak')}</Label>
      <span className={`tile-value ${run >= 3 ? 'text-warn-read' : ''}`}>
        {run} {run >= 3 && '🔥'}
      </span>
      <span className="field-hint">
        {t('days running')}
        {record > run && ` · ${t('record')} ${record}`}
      </span>
    </>
  );
}

function BestTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t, lang } = useI18n();
  const best = bestDay(monthDays);

  return (
    <>
      <Label icon="trophy">{t('Best day')}</Label>
      <span className="tile-value">{best === null ? '—' : <CountUp value={best.value} />}</span>
      <span className="field-hint">
        {best === null
          ? t('Nothing yet this month')
          : new Date(`${best.date}T00:00:00`).toLocaleDateString(lang, { day: 'numeric', month: 'short' })}
      </span>
    </>
  );
}

/** Часы месяца целиком, и сколько из них уже отстояно. */
function HoursTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t, n, hrs } = useI18n();
  const all = monthDays.reduce(
    (sum, day) => sum + day.shifts.reduce((inner, entry) => inner + entry.hours, 0),
    0,
  );
  const done = monthDays.reduce((sum, day) => sum + day.hours, 0);
  const shifts = monthDays.reduce(
    (sum, day) => sum + day.shifts.filter((entry) => entry.worked).length,
    0,
  );

  return (
    <>
      <Label icon="clock">{t('Hours')}</Label>
      <span className="tile-value">
        <CountUp value={all} format={hrs} />
      </span>
      <span className="field-hint">
        {/* The headline counts every shift on the month, worked or not, and the caption used to open «отработано 0 ч»… */}
        {done < all
          ? `${t('of them worked')} ${hrs(done)} ${t('h')} · ${n(shifts, 'shifts')}`
          : `${n(shifts, 'shifts')} ${t('this month')}`}
      </span>
    </>
  );
}

/** Twelve weeks as a spark of weekly sums — the year page has the full map. */
function HeatTile({ window }: { window: CalendarDayData[] }) {
  const { t } = useI18n();
  const today = todayKey();
  // Each week as the calendar adds it up, so this week's point is «This week».
  const byDate = new Map(window.map((day) => [day.date, earnedInRange(day)]));

  const weekday = (new Date(`${today}T00:00:00`).getDay() + 6) % 7;
  const start = shiftDays(today, -(11 * 7 + weekday));

  const weeks = Array.from({ length: 12 }, (_, weekIndex) => {
    let sum = 0;

    for (let dayIndex = 0; dayIndex < 7; dayIndex += 1) {
      const key = shiftDays(start, weekIndex * 7 + dayIndex);

      if (key <= today) sum += byDate.get(key) ?? 0;
    }

    return sum;
  });

  /* A line with no number on it. */
  const best = Math.max(0, ...weeks);
  const peak = Math.max(1, ...weeks);
  const W = 120;
  const H = 36;
  const step = W / 11;
  const points = weeks
    .map((sum, index) => `${index * step},${H - 3 - (sum / peak) * (H - 8)}`)
    .join(' ');

  return (
    <>
      <Label icon="calendar">{t('Twelve weeks')}</Label>
      <span className="tile-value">
        <CountUp value={weeks[11]} />
      </span>
      <svg viewBox={`0 0 ${W} ${H}`} className="mt-auto w-full" aria-hidden>
        <polyline
          points={points}
          fill="none"
          stroke="var(--accent)"
          strokeWidth="2"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
        <circle
          cx={11 * step}
          cy={H - 3 - (weeks[11] / peak) * (H - 8)}
          r="3"
          fill="var(--accent)"
        />
      </svg>
      <span className="field-hint">
        {best > 0 ? <>{t('Best week')}: <Money value={best} /></> : t('This week')}
      </span>
    </>
  );
}

function TipsTile({ monthDays }: { monthDays: CalendarDayData[] }) {
  const { t } = useI18n();
  const tips = monthDays.reduce((sum, day) => sum + (day.tips ?? 0) + (day.tips_cash ?? 0), 0);
  const earned = sumEarned(monthDays);

  return (
    <>
      <Label icon="coins">{t('Tips')}</Label>
      <span className="tile-value">
        <CountUp value={tips} />
      </span>
      <span className="field-hint">
        {earned > 0 ? `${Math.round((tips / earned) * 100)}% ${t('of earnings')}` : t('this month')}
      </span>
    </>
  );
}
