'use client';

import { useEffect, useMemo, useRef, useState } from 'react';

import { calendarApi } from '@/lib/api/calendar';
import { todayKey } from '@/lib/calendar/calendar-date';
import { HeatCell, heatGrid } from '@/lib/stats/year-heat';
import { heatEntry, heatTarget } from '@/lib/stats/heat-keys';
import { useRouter } from 'next/navigation';

import { calendarActions, useCalendar } from '@/lib/store/calendar';
import { useMoney } from '@/lib/settings/money';
import { useI18n } from '@/lib/i18n';
import { Icon } from '@/components/ui/icon';
import { Panel } from './panel';

/** The year as a strip of week columns — where the season fed the wallet and where it starved it. */
export function YearHeat() {
  const { t, lang } = useI18n();
  const { format } = useMoney();

  const router = useRouter();
  const [days, setDays] = useState<{ date: string; earned: number }[] | null>(null);
  /** The day under the pointer, named in the line under the grid while it is there. */
  const [hover, setHover] = useState<HeatCell | null>(null);
  /** The day chosen with a tap, a click or the arrows: named under the grid, with the way to it. */
  const [chosen, setChosen] = useState<HeatCell | null>(null);
  const picked = hover ?? chosen;

  useEffect(() => {
    const today = todayKey();
    const start = new Date(`${today}T12:00:00`);

    start.setDate(start.getDate() - 53 * 7);

    const from = start.toISOString().slice(0, 10);

    void calendarApi
      .days(from, today)
      .then((summary) => setDays(summary.days.map((day) => ({ date: day.date, earned: day.earned }))))
      .catch(() => setDays([]));
  }, []);

  /* Сетка начинается с первой недели, где вообще есть запись. */
  const grid = useMemo(() => {
    if (days === null) return null;

    const full = heatGrid(days, todayKey());
    // Первая неделя, в которой вообще есть запись.
    const from = full.weeks.findIndex((week) => week.some((cell) => cell.earned !== null));

    if (from <= 0) return full;

    /* Ведущие пустые недели срезаются. */
    return {
      weeks: full.weeks.slice(from),
      months: full.months
        .filter((month) => month.index >= from)
        .map((month) => ({ ...month, index: month.index - from })),
    };
  }, [days]);

  // The strip opens on the freshest weeks; the far left is a year ago.
  const strip = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (grid !== null && strip.current !== null)
      strip.current.scrollLeft = strip.current.scrollWidth;
  }, [grid]);

  const dates = useMemo(() => grid?.weeks.flat().map((cell) => cell.date) ?? [], [grid]);
  const entry = heatEntry(dates, chosen?.date ?? null, todayKey());

  if (grid === null || days === null || days.length < 30) return null;

  const onKeyDown = (event: React.KeyboardEvent<HTMLDivElement>) => {
    const from = (event.target as HTMLElement).dataset['date'];

    if (from === undefined) return;

    const to = heatTarget(dates, from, event.key);

    if (to === null) return;

    event.preventDefault();
    event.currentTarget.querySelector<HTMLElement>(`[data-date="${to}"]`)?.focus();
  };

  const open = (cell: HeatCell) => {
    useCalendar.setState({
      month: { year: Number(cell.date.slice(0, 4)), month: Number(cell.date.slice(5, 7)) },
    });
    calendarActions.select(cell.date);
    router.push('/dashboard');
  };

  const monthName = (month: number) =>
    new Date(2026, month - 1, 15).toLocaleDateString(lang, { month: 'short' });

  const say = (cell: HeatCell) => {
    const label = new Date(`${cell.date}T12:00:00`).toLocaleDateString(lang, {
      day: 'numeric',
      month: 'long',
    });

    if (cell.earned === null) return `${label} — ${t('not recorded')}`;

    return `${label} · ${format(cell.earned)}`;
  };

  return (
    <Panel
      title={t('The year in squares')}
      hint={t('Colour is the earnings quartile among the paid days. An empty cell is a day without a record — that is not a zero.')}
      /* Легенда «меньше — больше» переехала в шапку карточки: снизу она стояла
         в одной строке с наведённой подсказкой и они толкали друг друга. */
      action={
        <span className="flex items-center gap-1.5 text-[0.66rem] font-bold uppercase tracking-widest text-faint">
          {t('less')}
          {[14, 32, 55, 78, 100].map((share) => (
            <i
              key={share}
              className="inline-block h-3.5 w-3.5 rounded-[3px]"
              style={{ background: `color-mix(in oklab, var(--accent) ${share}%, var(--surface))` }}
            />
          ))}
          {t('more')}
        </span>
      }
    >
      {/* Клетка была ровно одиннадцать пикселей, и полсотни недель занимали семьсот из тысячи девятисот — половина… */}
      {/* Клетка тянется под ширину карточки, но не больше 26 px: год из двадцати девяти недель занимал половину… */}
      {/* On a phone never narrower than 20px a cell with 4px between, so a
          finger lands on the day it meant: squeezed, cells were five pixels
          and a tap opened the neighbour. The strip scrolls instead. */}
      <div ref={strip} className="overflow-x-auto pb-1">
        <div
          className="mx-auto"
          style={{
            maxWidth: `${grid.weeks.length * 26 + (grid.weeks.length - 1) * 4 + 32}px`,
            minWidth: `calc(var(--heat-min) * ${grid.weeks.length} + ${(grid.weeks.length - 1) * 4 + 3}px + 2rem)`,
          }}
        >
          {/* Подписи стоят в той же сетке, что и клетки. */}
          <div
            className="ml-8 grid h-4 gap-[4px] text-[0.62rem] text-faint"
            style={{ gridTemplateColumns: `repeat(${grid.weeks.length}, minmax(var(--heat-min), 1fr))` }}
          >
            {grid.months.map((month) => (
              <span
                key={`${month.index}-${month.label}`}
                className="whitespace-nowrap"
                style={{ gridColumnStart: month.index + 1 }}
              >
                {monthName(month.label)}
              </span>
            ))}
          </div>

          <div className="mt-1 flex items-start gap-[3px]">
            {/* Семь строк той же сетки, а не семь блоков по 18 px: клетка теперь тянется под ширину карточки, и жёсткая… */}
            <div
              className="grid w-8 flex-none gap-[4px] pr-1 text-right text-[0.62rem] text-faint"
              style={{ gridTemplateRows: 'repeat(7, 1fr)' }}
            >
              {[t('Mon'), '', t('Wed'), '', t('Fri'), '', t('Sun')].map((label, row) => (
                <div key={row} className="flex items-center justify-end">{label}</div>
              ))}
            </div>

            {/* Шестнадцать пикселей вместо одиннадцати: полсотни недель занимают тысячу с небольшим и заполняют карточку, а… */}
            <div
              role="group"
              aria-label={t('The year in squares')}
              className="grid flex-1 gap-[4px]"
              style={{ gridTemplateColumns: `repeat(${grid.weeks.length}, minmax(var(--heat-min), 1fr))` }}
              onKeyDown={onKeyDown}
            >
            {grid.weeks.map((week, index) => (
              <div key={index} className="grid gap-[4px]">
                {week.map((cell) => (
                  <button
                    key={cell.date}
                    type="button"
                    data-date={cell.date}
                    // One stop for the whole year; the arrows do the rest.
                    tabIndex={cell.date === entry ? 0 : -1}
                    aria-label={say(cell)}
                    aria-current={chosen?.date === cell.date ? 'date' : undefined}
                    /* Числа в клетках не печатаются — при пятидесяти трёх колонках они нечитаемы. */
                    title={say(cell)}
                    onMouseEnter={() => setHover(cell)}
                    onMouseLeave={() => setHover(null)}
                    onFocus={() => setChosen(cell)}
                    // A tap chooses the day and names it; leaving the page is
                    // the button under the grid. One touch used to open the
                    // calendar, and the day it opened was often the neighbour.
                    onClick={() => setChosen(cell)}
                    className="aspect-square w-full rounded-[3px] border"
                    style={
                      cell.level === null
                        ? { borderColor: 'var(--border)', background: 'transparent' }
                        : {
                            borderColor: 'transparent',
                            background: `color-mix(in oklab, var(--accent) ${[14, 32, 55, 78, 100][cell.level]}%, var(--surface))`,
                          }
                    }
                  />
                ))}
              </div>
            ))}
            </div>
          </div>
        </div>
      </div>

      <p className="mt-2 flex min-h-[1.75rem] flex-wrap items-center gap-x-2 text-[0.72rem] text-muted">
        {picked !== null ? say(picked) : ''}
        {/* Only while the line names the chosen day: under a pointer resting on another, the button would open a day the line is not about. */}
        {chosen !== null && (hover === null || hover.date === chosen.date) && (
          <button type="button" className="btn btn-quiet btn-sm" onClick={() => open(chosen)}>
            {t('Open the day')}
            <Icon name="chevron-right" size={13} />
          </button>
        )}
      </p>
    </Panel>
  );
}
