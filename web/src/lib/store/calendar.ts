'use client';

import { create } from 'zustand';

import { calendarApi } from '../api/calendar';
import { apiErrorMessage, HttpError } from '../api/http';
import {
  YearMonth,
  addMonths,
  buildMonthGrid,
  buildWeekGrid,
  currentMonth,
  keysBetween,
  monthBounds,
  shiftDays,
  todayKey,
  weekBounds,
} from '../calendar/calendar-date';
import {
  CalendarDayData,
  CalendarEvent,
  EventTemplate,
  EventTemplateSave,
  DaySave,
  DayShiftEntry,
  DaysResponse,
  EMPTY_SUMMARY,
  EventSave,
  Payout,
  SalesPosition,
  ShiftTemplate,
  WorkLocation,
  fineOf,
  toSavePayload,
} from '../calendar/models';
import { Baseline, baselineOf, comparableUpTo, previousWindow } from '../calendar/comparison';
import { withParts } from '@/lib/calendar/earned';
import { replayEdits } from '../calendar/day-draft';
import { schemeColourFor } from '../calendar/scheme';
import { hoursOn, workedByDefault } from '../calendar/shift-hours';
import { ColourScheme } from '../settings/settings';
import { useSettings } from '../settings/store';
import { PendingDay, offlineQueue } from './offline';

export type SummaryPeriod = 'month' | 'previous' | 'week' | 'all';

export const SUMMARY_PERIODS: { value: SummaryPeriod; label: string }[] = [
  { value: 'month', label: 'This month' },
  { value: 'previous', label: 'Last month' },
  { value: 'week', label: 'This week' },
  { value: 'all', label: 'All time' },
];

/** Wide enough to mean "everything" without the server needing a special case. */
export const ALL_TIME = { from: '2000-01-01', to: '2099-12-31' };

export type PaintScope = 'day' | 'week' | 'month';

export type DayStatus = 'saving' | 'queued' | 'failed';

/**
 * Where a load stands. Until it is `ready` nothing on the page may read an
 * empty list as "this person has none": an account with years in it looks
 * exactly like a new one while its lists are on the way, or when they could
 * not be read at all.
 */
export type LoadStatus = 'idle' | 'loading' | 'ready' | 'error';

/** What a shift carries on a day beyond being there: whether it was worked, the clock, the takings, the covers, the section. */
type ShiftRecord = DaySave['shifts'][number];

interface DayColour {
  date: string;
  colour: string | null;
}

/** One template put on, or taken off, a run of dates by the server's own hand. Put back on, a shift takes its record with it. */
interface StrokeAction {
  kind: 'stroke';
  templateId: number;
  dates: string[];
  mode: 'add' | 'remove';
  records?: Record<string, ShiftRecord>;
}

/** Colours set on days, and the colours they replaced. */
interface ColourAction {
  kind: 'colour';
  days: DayColour[];
  was: DayColour[];
}

/** One day the page held, as it was before an edit, and the version the edit left it on. */
interface DayAction {
  kind: 'day';
  date: string;
  payload: DaySave;
  after?: number;
}

/** A shift carried from one day to another, record and all. */
interface CarryAction {
  kind: 'carry';
  from: string;
  to: string;
  shiftId: number;
}

/**
 * One thing a step did, kept as what does it again rather than as copies of
 * the days it touched. The store holds the grid on screen and the clock's two
 * days, so a copy of any other date is a blank day, and putting that back
 * empties the real one. Each action is done by the server's own stroke or on a
 * version read for it, and is answered by the action that takes it back.
 */
type Action = StrokeAction | ColourAction | DayAction | CarryAction;

export interface UndoStep {
  label: string;
  /** In the order they are to be done. */
  actions: Action[];
}

/**
 * What came of an action: whether all of it went through, what takes back the
 * part that did, and what is left of it to do, to be asked again. A day whose
 * refusal was put to the person leaves nothing to do: they have chosen a side
 * of it, and doing the action again would write over the side they chose.
 * Neither does a shift that is no longer where the action expects it.
 */
interface Done {
  ok: boolean;
  back?: Action;
  rest?: Action;
}

interface CalendarState {
  month: YearMonth;
  selectedDate: string | null;
  templates: ShiftTemplate[];
  positions: SalesPosition[];
  locations: WorkLocation[];
  days: ReadonlyMap<string, CalendarDayData>;
  events: CalendarEvent[];
  eventTemplates: EventTemplate[];
  /** Whether the four lists above have been read. Once ready it stays so: a later read that fails leaves the lists as they were. */
  cataloguesStatus: LoadStatus;
  /** Whether `summary` is the period's: not until its read has answered, and not after a read of a period failed. */
  summaryStatus: LoadStatus;
  /** Why the lists or the period could not be read, for the card that offers to try again. */
  loadError: string | null;
  summary: DaysResponse;
  /** The dates `summary` was read for. The period and month on screen change before their read answers, and a figure taken from `summary` meanwhile would be the last period's. */
  summaryFor: { from: string; to: string } | null;
  previousSummary: DaysResponse;
  /** What the arrows beside the totals are set against: the whole previous period, or the same stretch of it while this one runs. */
  previousBaseline: Baseline;
  summaryPeriod: SummaryPeriod;
  payouts: Payout[];
  brush: ShiftTemplate | null;
  /** The palette entry being placed on days: «английский» onto Tue and Thu. */
  eventBrush: EventTemplate | null;
  patternBrush: boolean;
  colourBrush: string | null;
  paintScope: PaintScope;
  error: string | null;
  /** Whether anything is on its way to the server. */
  saving: boolean;
  /** Where a date's saves stand, for a panel to say so beside its fields. A date with nothing to report is absent. */
  dayStatus: ReadonlyMap<string, DayStatus>;
  /** Newest last; capped, and cleared of redo by any fresh change. */
  undoStack: UndoStep[];
  redoStack: UndoStep[];
  /** The banner can be waved away without forgetting the history. */
  undoVisible: boolean;
  /** Extra selected days beyond selectedDate; empty means single-day mode. */
  multiSelected: ReadonlySet<string>;
  pendingOffline: number;
  /** A save refused because another device edited the day first. */
  conflict: DayConflict | null;
  /** Why the last save of a date was turned down, for the panel that holds the field: the page's own alert sits a screen above it. */
  dayErrors: Map<string, string>;
  /** Counted up when a panel's edits are given up, so it starts over from the day. */
  draftsDropped: number;
}

/** Two sides of one day, put to the person. */
interface DayConflict {
  date: string;
  mine: DaySave;
  /** The queued copy the answer also settles. */
  queuedAt?: number;
  /** The version the other side stood at when the person was asked, which is all the answer can speak for. */
  askedOn?: number;
  /** For a save refused over a queued copy, the day it was typed on: what it says beyond the copy is what differs from this. */
  typedOn?: DaySave;
}

/** The calendar's state and every write against it. */
export const useCalendar = create<CalendarState>(() => ({
  month: currentMonth(),
  selectedDate: todayKey(),
  templates: [],
  positions: [],
  locations: [],
  days: new Map(),
  events: [],
  eventTemplates: [],
  cataloguesStatus: 'idle',
  summaryStatus: 'idle',
  loadError: null,
  summary: EMPTY_SUMMARY,
  summaryFor: null,
  previousSummary: EMPTY_SUMMARY,
  previousBaseline: baselineOf(EMPTY_SUMMARY),
  summaryPeriod: 'month',
  payouts: [],
  brush: null,
  eventBrush: null,
  patternBrush: false,
  colourBrush: null,
  paintScope: 'day',
  error: null,
  saving: false,
  dayStatus: new Map(),
  undoStack: [],
  redoStack: [],
  undoVisible: false,
  multiSelected: new Set(),
  pendingOffline: 0,
  conflict: null,
  dayErrors: new Map(),
  draftsDropped: 0,
}));

const set = useCalendar.setState;
const get = useCalendar.getState;

// ==== Ranges ====

export function gridRange(): { from: string; to: string } {
  const view = useSettings.getState().settings.view;
  const mondayFirst = useSettings.getState().settings.mondayFirst;

  if (view === 'year') {
    const year = get().month.year;

    return { from: `${year}-01-01`, to: `${year}-12-31` };
  }

  const weeks =
    view === 'week'
      ? buildWeekGrid(get().selectedDate ?? todayKey(), mondayFirst)
      : buildMonthGrid(get().month, mondayFirst);

  return { from: weeks[0][0].key, to: weeks[weeks.length - 1][6].key };
}

export function summaryRange(): { from: string; to: string } {
  const month = get().month;
  const anchor = `${month.year}-${`${month.month}`.padStart(2, '0')}-01`;

  switch (get().summaryPeriod) {
    case 'previous': {
      const previous = addMonths(month, -1);

      return monthBounds(`${previous.year}-${`${previous.month}`.padStart(2, '0')}-01`);
    }
    case 'week':
      return weekBounds(todayKey());
    case 'all':
      return ALL_TIME;
    default:
      return monthBounds(anchor);
  }
}

// ==== Loads ====

/** The read of the lists on its way, which every caller that arrives meanwhile shares. */
let cataloguesInFlight: Promise<void> | null = null;

/** Counts reads of the lists, so one overtaken by a newer read cannot land on top of it. */
let cataloguesRun = 0;

/**
 * Reads the shift templates, the sales positions, the places and the event
 * palette. The frame and the page both ask on start; they share one read.
 * `force` is for a caller that has just changed one of the lists: a read that
 * left before the change would hand it the lists without it.
 */
export function loadCatalogues({ force = false }: { force?: boolean } = {}): Promise<void> {
  if (cataloguesInFlight !== null && !force) return cataloguesInFlight;

  const run = ++cataloguesRun;

  if (get().cataloguesStatus !== 'ready') set({ cataloguesStatus: 'loading' });

  const read = (async () => {
    try {
      const [templates, positions, locations, eventTemplates] = await Promise.all([
        calendarApi.shifts(),
        calendarApi.sales(),
        calendarApi.locations(),
        // Forgivingly: the newest of the four, and the sidebar must not go
        // blank because one palette failed to load.
        calendarApi.eventTemplates().catch(() => []),
      ]);

      if (run !== cataloguesRun) return;

      // In the same breath as the lists, so nothing ever sees "ready" with
      // the lists still empty.
      set((state) => ({
        templates,
        positions,
        locations,
        eventTemplates,
        cataloguesStatus: 'ready',
        loadError: state.summaryStatus === 'error' ? state.loadError : null,
      }));
    } catch (error) {
      if (run !== cataloguesRun) return;

      const message = apiErrorMessage(error);

      // Lists read once stay on screen; only a page that never had them
      // says it could not load.
      set((state) =>
        state.cataloguesStatus === 'ready' ? { error: message } : { cataloguesStatus: 'error', loadError: message },
      );
    } finally {
      if (run === cataloguesRun) cataloguesInFlight = null;
    }
  })();

  cataloguesInFlight = read;

  return read;
}

/** The range the grid was last read for. */
let gridHeld: string | null = null;

export async function loadGrid(): Promise<void> {
  const { from, to } = gridRange();

  try {
    const [response, queued] = await Promise.all([calendarApi.days(from, to), offlineQueue.all()]);

    gridHeld = `${from}|${to}`;

    set((state) => {
      const days = new Map(response.days.map((day) => [day.date, day]));

      // The clock watches these two whatever month is on screen.
      for (const key of clockKeys()) {
        const held = state.days.get(key);

        if ((key < from || key > to) && held !== undefined) days.set(key, held);
      }

      for (const [key, held] of state.days) {
        const read = days.get(key);

        if (lanes.has(key) || (read !== undefined && behind(read, held))) days.set(key, held);
      }

      for (const { date } of queued) {
        const day = date >= from && date <= to ? withQueued(date, days.get(date), queued) : undefined;

        if (day !== undefined) days.set(date, day);
      }

      return { days, events: response.events };
    });
  } catch (error) {
    // The grid on screen read again, after an edit or a return to the page,
    // with no network or over a limit: what is shown is still the newest this
    // page has, with the queue laid over it, and the bar says it is offline.
    // Only a range never read has nothing to show, and says why.
    if (unreachedAgain(error) && gridHeld === `${from}|${to}`) return;

    set({ error: apiErrorMessage(error) });
  }
}

/** Whether a read was overtaken by what the store already holds. A read can leave before a save and answer after it, and taking it in would send the next save on a version the server has moved past. */
function behind(read: CalendarDayData, held: CalendarDayData | undefined): boolean {
  return (read.version ?? 0) < (held?.version ?? 0);
}

/** The two dates a shift running now can belong to. */
function clockKeys(): [string, string] {
  const today = todayKey();

  return [shiftDays(today, -1), today];
}

/** Whether the clock's days have been read once in this tab: after that, a day that appears is news too. */
let clockDaysRead = false;

/** Reads the clock's two days into the store, on any page and in any month. False where the server could not be asked. */
export async function loadClockDays(): Promise<boolean> {
  const [from, to] = clockKeys();

  try {
    const [{ days }, queued] = await Promise.all([calendarApi.days(from, to, { fresh: true }), offlineQueue.all()]);
    let changed = false;
    let moved = false;

    set((state) => {
      const next = new Map(state.days);

      for (const read of days) {
        const day = withQueued(read.date, read, queued) as CalendarDayData;
        const held = next.get(day.date);

        // A date with a save on the wire is about to be answered by something
        // newer than this read, and a lower version already has been.
        if (lanes.has(day.date) || behind(day, held)) continue;
        if (JSON.stringify(day) === JSON.stringify(held)) continue;

        next.set(day.date, day);
        changed = true;

        // The first read on a page is not news for the totals: the store was
        // empty, and a page that shows no totals would read three of them for
        // nothing. After it, a day that moved is, and so is one that appeared,
        // logged on another device while this tab was away.
        if (held !== undefined || clockDaysRead) moved = true;
      }

      return changed ? { days: next } : state;
    });

    clockDaysRead = true;

    if (moved) void loadSummary();

    return true;
  } catch {
    return false;
  }
}

/** One date as the server has it right now, and apart from it whatever the server has yet to hear. Throws where it cannot be asked. */
async function readDay(key: string): Promise<{ day: CalendarDayData | undefined; pending: PendingDay | undefined }> {
  const [{ days }, queued] = await Promise.all([calendarApi.days(key, key, { fresh: true }), offlineQueue.all()]);

  return {
    day: days.find((item) => item.date === key),
    pending: queued.find((item) => item.date === key && item.dead !== true),
  };
}

/** Lets a read into the store, unless the store already knows better. */
function takeIn(read: CalendarDayData): void {
  set((state) => {
    const held = state.days.get(read.date);
    // A stroke's answer has no week around the day to know its overtime or
    // its share of a wage by; the figures the range read had stay.
    const day = withParts(read, held);

    if (lanes.has(day.date) || behind(day, held)) return state;
    if (JSON.stringify(day) === JSON.stringify(held)) return state;

    return { days: new Map(state.days).set(day.date, day) };
  });
}

/** Counts reads of the totals, so a period switched while one is out cannot be overwritten by it. */
let summaryRun = 0;

/** The period whose totals were last read; their dates are `summaryFor`. */
let summaryPeriodHeld: SummaryPeriod | null = null;

export async function loadSummary(): Promise<void> {
  // Taken together, before anything is awaited: a period switched while this
  // read is out must not pair the new period's rule with the old dates.
  const period = get().summaryPeriod;
  const { from, to } = summaryRange();
  const run = ++summaryRun;

  if (get().summaryStatus !== 'ready') set({ summaryStatus: 'loading' });

  // The period before, so every figure on screen can say which way it moved:
  // the calendar month before a month, the week before a week. Read whole,
  // because the month's forecast is set against all of last month. A running
  // period's totals are set against the same stretch of it, asked for as a
  // range of its own so its total holds the share of a weekly or monthly
  // wage that this period's total holds. A failure here only costs the arrows;
  // the stretch failing alone leaves last month whole for the forecast.
  //
  // All four at once: nothing in one waits on another, and one after another
  // they kept the strip empty for four round trips.
  const before = previousWindow(period, from, to);
  const upTo = comparableUpTo(period, { from, to }, before, todayKey());
  const [main, previous, stretch, payouts] = await Promise.allSettled([
    calendarApi.days(from, to),
    calendarApi.days(before.from, before.to),
    upTo === null || upTo >= before.to ? Promise.resolve(null) : calendarApi.days(before.from, upTo),
    calendarApi.payouts(from, to),
  ]);

  // A newer read is out, for another period or after a save: this one's
  // figures are already old.
  if (run !== summaryRun) return;

  const whole = previous.status === 'fulfilled' ? previous.value : EMPTY_SUMMARY;
  const fair = stretch.status === 'fulfilled' ? (stretch.value ?? whole) : EMPTY_SUMMARY;

  set((state) => {
    // The totals on screen read again, after an edit made with no network or
    // over a limit. What is shown is still the newest this page has; turning
    // it into «could not load» took the calendar's figures away for a save
    // that is waiting in the queue. A part that could not be asked keeps what
    // it had. Another period, or one never read, has nothing to keep.
    const again = summaryPeriodHeld === period && state.summaryFor?.from === from && state.summaryFor.to === to;
    const kept = (part: PromiseSettledResult<unknown>): boolean =>
      again && part.status === 'rejected' && unreachedAgain(part.reason);
    const loadError = state.cataloguesStatus === 'error' ? state.loadError : null;

    return {
      ...(main.status === 'fulfilled'
        ? { summary: main.value, summaryFor: { from, to }, summaryStatus: 'ready' as const, loadError }
        : kept(main)
          ? { summaryStatus: 'ready' as const, loadError }
          : // Not the last period's figures under this period's name, and not
            // zeros that read as a month with nothing in it: the page says it
            // could not read them.
            { summaryStatus: 'error' as const, loadError: apiErrorMessage(main.reason) }),
      ...(kept(previous) || kept(stretch) ? {} : { previousSummary: whole, previousBaseline: baselineOf(fair) }),
      ...(payouts.status === 'fulfilled'
        ? { payouts: payouts.value }
        : kept(payouts)
          ? {}
          : { error: apiErrorMessage(payouts.reason) }),
    };
  });

  if (main.status === 'fulfilled') summaryPeriodHeld = period;
}

export function reload(): void {
  void loadGrid();
  void loadSummary();
}

/** What the "try again" on a page that could not load does: everything it reads, read afresh. */
export function retryLoads(): void {
  set({ error: null });
  void loadCatalogues({ force: true });
  reload();
}

// ==== Navigation ====

export const calendarActions = {
  previous: () => {
    set((state) => ({ month: addMonths(state.month, -1) }));
    reload();
  },
  next: () => {
    set((state) => ({ month: addMonths(state.month, 1) }));
    reload();
  },
  today: () => {
    set({ month: currentMonth(), selectedDate: todayKey() });
    reload();
  },
  goToMonth: (month: number) => {
    set((state) => ({ month: { ...state.month, month } }));
    reload();
  },
  select: (key: string) => set({ selectedDate: key }),
  /** Jumps to a date from somewhere else in the app. */
  openDate: (key: string) => {
    set({
      month: { year: Number(key.slice(0, 4)), month: Number(key.slice(5, 7)) },
      selectedDate: key,
    });
    reload();
  },
  setSummaryPeriod: (period: SummaryPeriod) => {
    set({ summaryPeriod: period });
    void loadSummary();
  },
  clearError: () => set({ error: null }),
  /** A panel closed on a figure it would not send: said in the page's alert, which outlives the panel. */
  notKept: (message: string) => set({ error: message }),
  dismissUndo: () => set({ undoVisible: false }),

  /** Cmd-click: a day joins or leaves the selection. */
  toggleMultiSelect: (key: string) =>
    set((state) => {
      const next = new Set(state.multiSelected);

      // The anchor day is part of the selection the first time it grows.
      if (next.size === 0 && state.selectedDate !== null) next.add(state.selectedDate);

      if (next.has(key)) next.delete(key);
      else next.add(key);

      if (next.size <= 1) return { multiSelected: new Set<string>() };

      return { multiSelected: next };
    }),

  /** Shift-click: everything between the current day and this one. */
  rangeSelect: (key: string) =>
    set((state) => {
      const from = state.selectedDate ?? key;

      return { multiSelected: new Set(keysBetween(from, key)) };
    }),

  clearMultiSelect: () => set({ multiSelected: new Set<string>() }),

  // ==== Brushes ====

  toggleBrush: (template: ShiftTemplate) =>
    set((state) => ({
      patternBrush: false,
      colourBrush: null,
      eventBrush: null,
      brush: state.brush?.id === template.id ? null : template,
    })),
  toggleEventBrush: (template: EventTemplate) =>
    set((state) => ({
      patternBrush: false,
      colourBrush: null,
      brush: null,
      eventBrush: state.eventBrush?.id === template.id ? null : template,
    })),
  togglePatternBrush: () =>
    set((state) => ({ brush: null, colourBrush: null, eventBrush: null, patternBrush: !state.patternBrush })),
  toggleColourBrush: (colour: string | null) =>
    set((state) => ({
      brush: null,
      eventBrush: null,
      patternBrush: false,
      colourBrush: state.colourBrush === colour ? null : colour,
    })),
  clearBrush: () => set({ brush: null, eventBrush: null, patternBrush: false, colourBrush: null }),
  setPaintScope: (scope: PaintScope) => set({ paintScope: scope }),
};

/** The dates one click covers, given the scope in force. */
export function scopeOf(key: string): string[] {
  const scope = get().paintScope;

  if (scope === 'week') {
    const { from, to } = weekBounds(key);

    return keysBetween(from, to);
  }

  if (scope === 'month') {
    const { from, to } = monthBounds(key);

    return keysBetween(from, to);
  }

  return [key];
}

/** Which template the weekly pattern would place on a date, if any. */
export function patternTemplateFor(key: string): ShiftTemplate | null {
  const weekday = new Date(`${key}T00:00:00`).getDay();
  const id = useSettings.getState().settings.weekdayShifts[weekday];

  if (id === undefined) return null;

  return get().templates.find((template) => template.id === id) ?? null;
}

// ==== Undo ====

const UNDO_DEPTH = 20;

/** Fresh changes remembered so far, so an undo still on its way can tell that one has ended the redo. */
let remembered = 0;

/** Keeps what takes a change back. Any fresh change ends what could be redone. */
function rememberStep(label: string, actions: Action[]): void {
  if (actions.length === 0) return;

  remembered += 1;

  set((state) => ({
    undoStack: [...state.undoStack.slice(-(UNDO_DEPTH - 1)), { label, actions }],
    redoStack: [],
    undoVisible: true,
  }));
}

/**
 * What undo of an edit puts back: the day the edit was built on. That is the
 * read it was made from where it had one of its own, and otherwise the day the
 * page holds. Of a date the page never read there is nothing true to go back
 * to, and nothing is kept. It is only remembered once the edit has gone
 * through, in `drain` or `refused`: one refused never changed the day, and its
 * undo would write over whatever the person kept instead.
 */
function editOf(key: string, options: SaveOptions): DayAction | undefined {
  if ('builtOn' in options) return { kind: 'day', date: key, payload: toSavePayload(options.builtOn) };

  const held = get().days.get(key);
  const { from, to } = gridRange();

  // Inside the grid a date with no day is one the read found empty.
  if (held === undefined && (key < from || key > to)) return undefined;

  return { kind: 'day', date: key, payload: toSavePayload(held) };
}

/** Puts an edit that has gone through on the undo stack, once however many saves its lane sends. */
function rememberEdit(lane: Lane): void {
  if (lane.edit === undefined || lane.remembered) return;

  lane.remembered = true;
  rememberStep('Edited a day', [lane.edit]);
}

/**
 * Does a step, and answers with the step that takes it back, made of what
 * actually went through, so that taking it back touches nothing else, and with
 * what is left of it to do: the part of the action that fell short and every
 * action after it. Nothing is left where the action that fell short cannot be
 * asked again.
 */
async function applyStep(step: UndoStep): Promise<{ back: UndoStep; rest: UndoStep }> {
  const back: Action[] = [];
  const rest: Action[] = [];

  set({ saving: true, error: null });

  for (const [at, action] of step.actions.entries()) {
    const done = await perform(action);

    if (done.back !== undefined) back.unshift(done.back);

    if (!done.ok) {
      if (done.rest !== undefined) rest.push(done.rest, ...step.actions.slice(at + 1));

      break;
    }
  }

  set({ saving: lanes.size > 0 });

  // A stroke's answer does not name what else is on its days, so they are read again.
  if (step.actions.some((action) => action.kind !== 'day')) void loadGrid();

  void loadSummary();

  return { back: { label: step.label, actions: back }, rest: { label: step.label, actions: rest } };
}

function perform(action: Action): Promise<Done> {
  switch (action.kind) {
    case 'stroke':
      return strike(action);
    case 'colour':
      return colour(action);
    case 'day':
      return putDay(action);
    case 'carry':
      return carry(action.from, action.to, action.shiftId, false);
  }
}

/** Undo and redo one at a time: a second press waits for the first, which is still reading what to send. */
let stepping: Promise<unknown> = Promise.resolve();

/**
 * Takes the newest step off a stack and does it. It stays on the stack while it
 * is on its way, and is then replaced by whatever of it is left to do, so a
 * press that went nowhere can be pressed again. Where a fresh change has ended
 * the redo meanwhile, what is left of a redo goes with it, and an undo leaves
 * nothing to redo.
 */
function takeStep(from: 'undoStack' | 'redoStack'): Promise<void> {
  const run = stepping.then(async () => {
    const step = get()[from].at(-1);

    if (step === undefined) return;

    const before = remembered;
    const { back, rest } = await applyStep(step);

    // A fresh change made meanwhile has ended the redo, this undo's with it:
    // redone, it would go over that change.
    if (from === 'undoStack' && remembered !== before) back.actions = [];

    set((state) => {
      const stack = state[from];
      const at = stack.lastIndexOf(step);
      const left =
        at === -1
          ? stack
          : [...stack.slice(0, at), ...(rest.actions.length > 0 ? [rest] : []), ...stack.slice(at + 1)];

      if (back.actions.length === 0) return { [from]: left };

      return from === 'undoStack'
        ? { undoStack: left, redoStack: [...state.redoStack, back] }
        : { redoStack: left, undoStack: [...state.undoStack.slice(-(UNDO_DEPTH - 1)), back], undoVisible: true };
    });
  });

  stepping = run.catch(() => undefined);

  return run;
}

export function undo(): Promise<void> {
  return takeStep('undoStack');
}

export function redo(): Promise<void> {
  return takeStep('redoStack');
}

/**
 * Puts a day back as the page held it before an edit, on the version the edit
 * left it at: a day changed since on another device is put to the person, not
 * written over. A day the page has moved away from is read for what the redo
 * will need, never guessed at.
 */
async function putDay(action: DayAction): Promise<Done> {
  const { date, payload, after } = action;

  await daySettled(date);

  let now = get().days.get(date);
  const version = after ?? now?.version;

  // The edit never reached the server, and there is nothing to say what it would go back over.
  if (version === undefined) return { ok: true };

  if (now === undefined) {
    try {
      now = (await readDay(date)).day;
    } catch (error) {
      set({ error: apiErrorMessage(error) });

      return mayGoThrough(error) ? { ok: false, rest: action } : { ok: false };
    }
  }

  refusals.delete(date);

  const outcome = await saveDay(date, { ...payload, version }, { undoable: false });

  // Put to the person, who has chosen a side of the day by now.
  if (outcome === 'conflict') return { ok: false };
  // A save of the person's own behind this one can have been what was refused,
  // which this one has no part in, and then nothing says it is worth another go.
  if (outcome === 'failed') return afterFailed(date, action);

  // Held in the queue, it goes out by itself. Like an edit queued the same way,
  // taking it back goes out on whatever version the page holds by then.
  const landedOn = outcome === 'landed' ? get().days.get(date)?.version : undefined;

  return { ok: true, back: { kind: 'day', date, payload: toSavePayload(now), after: landedOn } };
}

/** Whether a shift's record says more than a stroke putting it back would: the stroke puts on the template as it stands, and the rest has to follow by hand. */
function carries(record: ShiftRecord | undefined, date: string, templateId: number): record is ShiftRecord {
  if (record === undefined) return false;

  const template = get().templates.find((item) => item.id === templateId);

  if (template === undefined) return true;

  const fresh = placeholderFor(template, date);

  return (
    record.worked !== fresh.worked ||
    record.needs_cover ||
    record.auto_closed === true ||
    (record.actual_start ?? null) !== null ||
    (record.actual_end ?? null) !== null ||
    (record.revenue ?? null) !== null ||
    (record.guests ?? null) !== null ||
    (record.zone ?? 'unset') !== 'unset' ||
    (record.break_minutes ?? fresh.break_minutes) !== fresh.break_minutes
  );
}

/**
 * Puts a template on, or takes it off, a run of dates by the server's own
 * stroke, and answers with the stroke over the dates it changed the other way.
 * A date the stroke found already as asked is left out of that, so an undo
 * leaves alone a shift that was there before or that another device put there.
 *
 * Before taking a shift off, what it carries is read from the server, so that
 * putting it back puts the worked hours and the takings back with it. `read`
 * is such a read already made.
 *
 * Where there is no network to ask the server by, each date goes as a whole
 * day instead, built on the day the page shows, down its lane and into the
 * offline queue like an edit in the day panel, to go out on the version it was
 * built on once the network is back. So does a date whose edit is still
 * waiting in the queue: the server's stroke works on what the server has, and
 * misses what only the copy holds. Taking off a shift put on without a network
 * would find nothing there to take, and the copy would then put it back.
 * `shown` is the page's days as they were before the stroke was shown on them.
 */
async function strike(
  action: StrokeAction,
  read?: ReadonlyMap<string, CalendarDayData>,
  shown?: ReadonlyMap<string, CalendarDayData | undefined>,
): Promise<Done> {
  const { templateId, mode } = action;
  const dates = [...new Set(action.dates)].sort();

  if (dates.length === 0) return { ok: true };

  // A save still on its way would be answered on a version the stroke has moved.
  await Promise.all(dates.map(daySettled));

  const held = (date: string): CalendarDayData | undefined => dayBefore(date, shown);
  const byDay = new Set(dates.filter((date) => held(date)?.queued_at !== undefined));
  /** Why the server could not be asked, where that sent the stroke day by day. */
  let unreachable: unknown;

  const records: Record<string, ShiftRecord> = {};

  if (mode === 'remove') {
    let standing = read;

    if (standing === undefined && byDay.size < dates.length) {
      try {
        const { days } = await calendarApi.days(dates[0], dates[dates.length - 1], { fresh: true });

        standing = new Map(days.map((day) => [day.date, day]));
      } catch (error) {
        if (!noNetwork(error)) {
          set({ error: apiErrorMessage(error) });

          return mayGoThrough(error) ? { ok: false, rest: action } : { ok: false };
        }

        unreachable = error;

        for (const date of dates) byDay.add(date);
      }
    }

    for (const date of dates) {
      const from = byDay.has(date) || standing === undefined ? held(date) : standing.get(date);
      const record = toSavePayload(from).shifts.find((entry) => entry.shift_id === templateId);

      if (record !== undefined) records[date] = record;
    }
  }

  const recorded =
    mode === 'add' ? dates.filter((date) => !byDay.has(date) && carries(action.records?.[date], date, templateId)) : [];
  const plain = dates.filter((date) => !recorded.includes(date) && !byDay.has(date));
  const changed: string[] = [];
  let ok = true;
  // Whether what fell short can be asked again: not a day whose refusal was put to the person.
  let again = true;

  for (let at = 0; ok && at < plain.length; at += STROKE_DATES) {
    let painted: Awaited<ReturnType<typeof calendarApi.bulk>>;

    // Only the request itself decides whether there was a network: the dates
    // of a stroke that landed are never written again day by day.
    try {
      painted = await calendarApi.bulk(plain.slice(at, at + STROKE_DATES), templateId, mode);
    } catch (error) {
      if (noNetwork(error)) {
        unreachable = error;

        for (const date of plain.slice(at)) byDay.add(date);

        break;
      }

      set({ error: apiErrorMessage(error) });
      ok = false;
      again = mayGoThrough(error);

      break;
    }

    const now = get().days;
    const left: CalendarDayData[] = [];

    for (const day of painted) {
      // An older server does not say; every day it named was one it changed.
      if (day.changed === false) continue;

      changed.push(day.date);

      const before = now.get(day.date);
      const after = before === undefined ? null : afterStroke(before, day.version, templateId, mode);

      if (after !== null) left.push(after);
    }

    showStruck(left);
  }

  const template = get().templates.find((item) => item.id === templateId);
  /** Whether a date had to be left out for want of anything to build on. The rest go on without it. */
  let missed = false;

  for (const date of [...byDay].sort()) {
    if (!ok) break;

    // What the shift carried, where an undo put it back; otherwise a fresh one.
    const record = action.records?.[date];

    // Nothing to show a shift by that the page does not know.
    if (mode === 'add' && record === undefined && template === undefined) {
      ok = false;
      again = false;

      break;
    }

    const outcome = await writeByDay(
      date,
      (payload) => {
        const had = payload.shifts.some((entry) => entry.shift_id === templateId);

        if (had === (mode === 'add')) return false;

        payload.shifts =
          mode === 'add'
            ? [...payload.shifts, record === undefined ? entryFor(template as ShiftTemplate, date) : { ...record }]
            : payload.shifts.filter((entry) => entry.shift_id !== templateId);

        return true;
      },
      shown,
    );

    if (outcome === 'landed' || outcome === 'queued') changed.push(date);
    // Outside the grid, where the page knows nothing of the day to build on.
    else if (outcome === 'unread') missed = true;
    else if (outcome !== 'left') {
      ok = false;
      again = outcome === 'failed' && mayGoThrough(refusals.get(date));
      refusals.delete(date);
    }
  }

  if (missed) {
    set({ error: apiErrorMessage(unreachable) });
    ok = false;
  }

  // A shift with a record goes back on the day as it stands now, on the
  // version read for it, with everything it carried.
  for (const date of recorded) {
    if (!ok) break;

    const record = action.records?.[date] as ShiftRecord;

    refusals.delete(date);

    const outcome = await rewriteDay(date, (payload) => {
      if (payload.shifts.some((entry) => entry.shift_id === templateId)) return false;

      payload.shifts.push({ ...record });

      return true;
    });

    if (outcome === 'landed' || outcome === 'queued') changed.push(date);
    else if (outcome !== 'left') {
      ok = false;
      // Nothing was read to write on, which is worth another go; a refusal is as it was.
      again = outcome === 'unread' || (outcome === 'failed' && mayGoThrough(refusals.get(date)));
      refusals.delete(date);
    }
  }

  changed.sort();

  // The stroke again over what it has not done yet: the server's stroke leaves
  // a date already as asked alone, and a record goes on only where the shift is missing.
  const rest = ok || !again ? undefined : stillToStrike(action, changed);

  if (changed.length === 0) return { ok, rest };

  return {
    ok,
    rest,
    back:
      mode === 'add'
        ? { kind: 'stroke', templateId, dates: changed, mode: 'remove' }
        : {
            kind: 'stroke',
            templateId,
            dates: changed,
            mode: 'add',
            records: Object.fromEntries(changed.flatMap((date) => (records[date] === undefined ? [] : [[date, records[date]]]))),
          },
  };
}

/** What of a stroke is left once the given dates are done. */
function stillToStrike(action: StrokeAction, done: string[]): StrokeAction | undefined {
  const dates = [...new Set(action.dates)].filter((date) => !done.includes(date));

  if (dates.length === 0) return undefined;

  const kept = action.records;
  const records =
    kept === undefined
      ? undefined
      : Object.fromEntries(dates.flatMap((date) => (kept[date] === undefined ? [] : [[date, kept[date]]])));

  return { ...action, dates, records };
}

/** Sets colours by the server's own stroke, showing them at once, and answers with the colours put back. */
async function colour({ days, was }: ColourAction): Promise<Done> {
  if (days.length === 0) return { ok: true };

  const rollback = new Map(days.map(({ date }) => [date, get().days.get(date)]));
  const { from, to } = gridRange();

  set((state) => {
    const next = new Map(state.days);

    for (const { date, colour: value } of days) {
      const held = next.get(date);

      // A day with nothing on it and no colour is not worth inventing here,
      // and outside the grid the page keeps no days at all.
      if (held === undefined && (value === null || date < from || date > to)) continue;

      next.set(date, { ...(held ?? blankDay(date)), colour: value });
    }

    return { days: next };
  });

  const painted = new Set<string>();
  let again = true;

  // A day waiting in the queue goes whole, on the copy, as it does in strike:
  // the server's stroke works on what the server has, which the copy is not.
  // So does every day once there is no network to ask by.
  const byDay = days.filter(({ date }) => rollback.get(date)?.queued_at !== undefined);
  const stroked = days.filter((day) => !byDay.includes(day));
  let unreachable: unknown;
  let failed: unknown;
  const unchanged = new Set<string>();

  for (let at = 0; at < stroked.length; at += STROKE_DATES) {
    const run = stroked.slice(at, at + STROKE_DATES);

    let coloured: CalendarDayData[];

    try {
      coloured = await calendarApi.colourDays(run);
    } catch (error) {
      if (noNetwork(error)) {
        unreachable = error;
        byDay.push(...stroked.slice(at));
      } else {
        failed = error;
        again = mayGoThrough(error);
      }

      break;
    }

    for (const day of coloured) takeIn(day);
    for (const { date } of run) painted.add(date);
  }

  for (const { date, colour: value } of failed === undefined ? byDay : []) {
    const outcome = await writeByDay(
      date,
      (payload) => {
        if (sameColour(payload.colour, value)) return false;

        payload.colour = value;

        return true;
      },
      rollback,
    );

    if (outcome === 'landed' || outcome === 'queued' || outcome === 'left') {
      painted.add(date);

      // Already that colour in the copy waiting for it: nothing for undo to take back.
      if (outcome === 'left') unchanged.add(date);

      continue;
    }

    // Outside the grid nothing is known of the day to build on, and the rest
    // go on without it. A refusal has said its own word already.
    if (outcome === 'unread') {
      failed = unreachable;

      continue;
    }

    again = outcome === 'failed' && mayGoThrough(refusals.get(date));
    refusals.delete(date);

    break;
  }

  if (painted.size < days.length) {
    set((state) => {
      const next = new Map(state.days);

      for (const { date } of days) {
        const before = rollback.get(date);

        // A date put to the person shows the other side, as the question reads it.
        if (painted.has(date) || lanes.has(date) || state.conflict?.date === date) continue;
        if (before === undefined) next.delete(date);
        else next.set(date, before);
      }

      return failed === undefined ? { days: next } : { days: next, error: apiErrorMessage(failed) };
    });
  }

  const done = (list: DayColour[]) => list.filter(({ date }) => painted.has(date) && !unchanged.has(date));
  const left = (list: DayColour[]) => list.filter(({ date }) => !painted.has(date));
  const rest: ColourAction | undefined =
    painted.size === days.length || !again ? undefined : { kind: 'colour', days: left(days), was: left(was) };
  const ok = painted.size === days.length;

  if (done(days).length === 0) return { ok, rest };

  return { ok, rest, back: { kind: 'colour', days: done(was), was: done(days) } };
}

// ==== Writes ====

const isConflict = (error: unknown): boolean => error instanceof HttpError && error.status === 409;

/** Turned away before anybody looked at it: over a limit, timed out on the way in, or a server not taking requests, which is also what renewing a session says when it could not be done just now. Nothing was decided about the day. */
const askedToWait = (error: unknown): error is HttpError =>
  error instanceof HttpError && (error.status === 429 || error.status === 408 || error.status === 503);

/** Turned down for good: the shift is gone, the day is not this account's to write, or the write itself is wrong. Sent again it gets the same answer. */
const turnedDown = (error: unknown): boolean =>
  error instanceof HttpError && (error.status === 400 || error.status === 403 || error.status === 404);

/**
 * Whether an undo or a redo that ran into this is worth pressing again: a
 * request that got no answer, or a server that could not take it just now.
 * Not one turned down for good, which would stand at the top of the stack
 * and be turned down on every press, nor one put to the person, nor a session
 * that has ended. Unknown is no.
 */
const mayGoThrough = (error: unknown): boolean =>
  error !== undefined &&
  !isConflict(error) &&
  !turnedDown(error) &&
  !(error instanceof HttpError && error.status === 401);

/** Why the last save of a date was refused, for an undo to tell whether asking again could go through. */
const refusals = new Map<string, unknown>();

/** What a write by `rewriteDay` or `saveDay` that came back failed leaves to do: `rest` where asking again could go through. */
function afterFailed(date: string, rest: Action): Done {
  const why = refusals.get(date);

  refusals.delete(date);

  return mayGoThrough(why) ? { ok: false, rest } : { ok: false };
}

/**
 * A save that never reached anyone, as opposed to one a server considered and
 * refused: that is what goes to the queue. One told to wait was not considered
 * either, and is held the same way. Whether the network was there is the
 * request's to say, as for a stroke: a refusal stays a refusal however the
 * browser rates its connection.
 */
function isOffline(error: unknown): boolean {
  return noNetwork(error) || askedToWait(error);
}

/**
 * No network at all, which is what sends a stroke to the queue day by day. Not
 * a server asking for a pause: a stroke turned away for that is undone on the
 * page and said to be, and pressed again; its undo stays on the stack. Nor a
 * server that answered: a browser can call itself offline behind some VPNs
 * while requests still go, and a refusal is not to be queued as a stroke.
 */
function noNetwork(error: unknown): boolean {
  if (error instanceof HttpError) return false;

  return error instanceof TypeError || (typeof navigator !== 'undefined' && !navigator.onLine);
}

/**
 * Why a read of what is on screen again may leave it there: no network, or a
 * server asking for a pause. A server that answered with anything else is said.
 */
function unreachedAgain(error: unknown): boolean {
  return noNetwork(error) || askedToWait(error);
}

/** How long the queue is left alone where the server asked for a pause and did not say how long. */
const PAUSE_SECONDS = 10;

/** No pause is honoured for longer than this, whatever the header says. */
const LONGEST_PAUSE_SECONDS = 300;

let resend: ReturnType<typeof setTimeout> | null = null;

/**
 * Sends the queue again once a pause the server asked for is over. A network
 * that went away says when it is back; a limit says nothing when it lifts,
 * and without this a day held for one would wait until the person noticed.
 * One timer however many were turned away: they wait in the one queue.
 */
function resendAfter(seconds: number | null): void {
  if (resend !== null) return;

  const wait = Math.min(Math.max(seconds ?? PAUSE_SECONDS, 1), LONGEST_PAUSE_SECONDS);

  resend = setTimeout(() => {
    resend = null;
    void flushOffline();
  }, wait * 1000);
}

export interface SaveOptions {
  /** False for a write the app made by itself: there is nothing of the person's to take back. */
  undoable?: boolean;
  /** A 409 reported rather than put to the person, for a write that answers it by reading the day again. */
  quietConflict?: boolean;
  /** The read this save was built on, where that is fresher than the day in the store. */
  builtOn?: CalendarDayData;
}

/** Where a save ended up. */
export type SaveOutcome = 'landed' | 'queued' | 'conflict' | 'failed';

/** One date's saves: at most one on the wire, and only the newest behind it, since each is the whole day. */
interface Lane {
  waiting: DaySave | null;
  /** The day as the store held it when the waiting save joined, which is what it was built on. */
  waitingOn: CalendarDayData | undefined;
  /** Whether the save at the head was built on a read of its own, so that what waits behind it never saw it. */
  readItsOwn: boolean;
  /** What to put back if a save is refused: the last the server agreed to. */
  rollback: CalendarDayData | undefined;
  /** The queued copy this lane's saves were built on, by when it was queued. */
  carries: number | undefined;
  /** What undo puts back, told each version the lane lands on: undo goes out on the last of them. */
  edit: DayAction | undefined;
  /** Whether that is on the undo stack yet. */
  remembered: boolean;
  drained: Promise<SaveOutcome>;
}

const lanes = new Map<string, Lane>();

/** Lanes opened so far, so a read can tell whether a save slipped past it. */
let opened = 0;

function statusOf(key: string, status: DayStatus | null): void {
  set((state) => {
    const next = new Map(state.dayStatus);

    if (status === null) next.delete(key);
    else next.set(key, status);

    // A date that is saving again, saved or queued has nothing left to explain.
    if (status === 'failed' || !state.dayErrors.has(key)) return { dayStatus: next };

    const errors = new Map(state.dayErrors);

    errors.delete(key);

    return { dayStatus: next, dayErrors: errors };
  });
}

/** Resolves once nothing is left to send for a date. Whoever builds a day from the store waits here first, or it would be built from what a save is about to replace. */
export function daySettled(key: string): Promise<unknown> {
  return lanes.get(key)?.drained ?? Promise.resolve();
}

/** Puts a date back on what the server last agreed to. */
function rollBack(key: string, day: CalendarDayData | undefined): void {
  set((state) => {
    const next = new Map(state.days);

    if (day === undefined) next.delete(key);
    else next.set(key, day);

    return { days: next };
  });
}

/** Saves for one date run one after another, never side by side: two at once would carry the same version, and the second would come back a 409 the person did nothing to earn. */
export function saveDay(key: string, request: DaySave, options: SaveOptions = {}): Promise<SaveOutcome> {
  const running = lanes.get(key);

  if (running !== undefined) {
    // Each save is the whole day, so the newest says everything the one it
    // replaces would have.
    running.waiting = request;
    running.waitingOn = get().days.get(key);

    return running.drained;
  }

  const edit = options.undoable === false ? undefined : editOf(key, options);
  const base = options.builtOn ?? get().days.get(key);
  const lane: Lane = {
    waiting: request,
    waitingOn: undefined,
    readItsOwn: 'builtOn' in options,
    rollback: base,
    carries: base?.queued_at,
    edit,
    remembered: false,
    drained: Promise.resolve('landed'),
  };

  lanes.set(key, lane);
  opened += 1;
  statusOf(key, 'saving');
  set({ saving: true, error: null });

  lane.drained = drain(key, lane, options.quietConflict === true);

  return lane.drained;
}

async function drain(key: string, lane: Lane, quietConflict: boolean): Promise<SaveOutcome> {
  const first = lane.waiting;
  let landed = false;

  // What became of the save that opened the lane, the one its caller is waiting
  // to hear about. A newer day going out behind it does not carry what it said.
  let outcome: SaveOutcome | undefined;

  while (lane.waiting !== null) {
    const request = lane.waiting;
    const readItsOwn = lane.readItsOwn;

    lane.waiting = null;
    lane.readItsOwn = false;

    try {
      const day = await calendarApi.saveDay(key, request);

      landed = true;
      outcome ??= 'landed';
      // The save's answer has no week around the day, so the overtime and
      // the share of a wage the last read worked out stay until refreshParts
      // brings the new ones; a rollback to this answer keeps them too.
      const kept = withParts(day, get().days.get(key));

      lane.rollback = kept;
      if (lane.edit !== undefined) lane.edit.after = day.version;
      rememberEdit(lane);
      set((state) => ({ days: new Map(state.days).set(key, withParts(day, state.days.get(key))) }));

      // Written against the version this save has just replaced. One sent
      // without a version asked for last-write-wins and keeps it.
      const next = lane.waiting as DaySave | null;

      if (next !== null && next.version !== undefined && day.version !== undefined) {
        lane.waiting = readItsOwn ? overLanded(next, lane.waitingOn, day) : { ...next, version: day.version };
      }
    } catch (error) {
      // Refused for what it said, which is no verdict on the newer day behind
      // it. That one goes out and answers for itself; only a save with nothing
      // behind it ends the lane as failed. A 409 or a dead network would only
      // repeat, and have paths of their own for the newest.
      if (lane.waiting !== null && !isConflict(error) && !isOffline(error)) {
        outcome ??= 'failed';

        continue;
      }

      const newest = lane.waiting ?? request;

      // Closed before anything below waits on the network, so a save that
      // arrives meanwhile opens a lane of its own instead of going unsent.
      finish(key);

      const ended = await refused(key, lane, newest, error, quietConflict && !landed && newest === request);

      if (landed) {
        void loadSummary();
        void refreshParts();
      }

      return outcome ?? (newest === first ? ended : 'failed');
    }
  }

  statusOf(key, null);
  finish(key);

  // A queued copy this save was built on has now been said; sent later it would
  // only come back a 409 and hold up everything behind it. One it was not built
  // on still holds something nothing else does.
  if (get().pendingOffline > 0) {
    const queued = (await offlineQueue.all()).find((item) => item.date === key);

    // A copy turned down for good goes once the person has saved the day
    // afresh: what they have now said of it is what stands.
    if (queued?.queuedAt === lane.carries || queued?.dead === true) await offlineQueue.remove(key);
    else if (queued !== undefined) statusOf(key, 'queued');

    set({ pendingOffline: (await offlineQueue.all()).length });
  }

  void loadSummary();
  void refreshParts();

  return outcome ?? 'landed';
}

/**
 * A day's overtime and its share of a wage move with its neighbours: a shift
 * put on Friday can push the week past its threshold, one taken off Tuesday
 * hands its share of the month's wage to the other days. A save's answer
 * cannot say so, so once it lands the days on screen are read again for those
 * two figures and nothing else; whatever else is on them stays as the store
 * has it. A day read at another version than the one held is left for the
 * next read, as is one with a save still on the wire.
 */
async function refreshParts(): Promise<void> {
  const { from, to } = gridRange();

  try {
    // From the server, never the offline copy: the shares move without the
    // version moving, so a cached range would pass the check below unnoticed.
    const { days } = await calendarApi.days(from, to, { fresh: true });
    const read = new Map(days.map((day) => [day.date, day]));

    set((state) => {
      let next: Map<string, CalendarDayData> | null = null;

      for (const [key, held] of state.days) {
        if (key < from || key > to || lanes.has(key)) continue;

        const fresh = read.get(key);

        // A date the server has nothing on has no part of anything.
        if (fresh !== undefined && (fresh.version ?? 0) !== (held.version ?? 0)) continue;

        const overtime = fresh?.overtime ?? 0;
        const salary = fresh?.salary ?? 0;

        if ((held.overtime ?? 0) === overtime && (held.salary ?? 0) === salary) continue;

        next ??= new Map(state.days);
        next.set(key, { ...held, overtime, salary });
      }

      return next === null ? state : { days: next };
    });
  } catch {
    // The figures the last read worked out stay; the next read corrects them.
  }
}

/** A save made while a write from a read of its own was out: it never saw that write, and on the new version it would undo it. Only what it changed goes over the answer. Where both changed one thing it keeps its old version, to be refused and put to the person. */
function overLanded(waiting: DaySave, builtOn: CalendarDayData | undefined, landed: CalendarDayData): DaySave {
  const { day, contested } = replayEdits(waiting, toSavePayload(builtOn), toSavePayload(landed));

  return { ...day, version: contested ? waiting.version : landed.version };
}

function finish(key: string): void {
  lanes.delete(key);
  set({ saving: lanes.size > 0 });
}

/** What goes in the queue for a save that could not go out. A copy already there holds what nothing else does: a save built on it has said all that. One it was not built on goes under it: what the save itself changed is the newest word, whichever way the copy had that field, and the copy keeps what only it holds. */
function queueEntry(key: string, body: DaySave, lane: Lane, held: PendingDay | undefined): PendingDay {
  const queuedAt = Date.now();

  if (held === undefined) return { date: key, body, queuedAt, base: toSavePayload(lane.rollback) };
  if (held.queuedAt === lane.carries) return { date: key, body, queuedAt, base: held.base };

  // Laid over the copy and over what it was edited on alike, so that what the
  // save changed stops counting as the copy's edit. It was typed over the day
  // as the store had it, so a field it only carried across says nothing.
  const built = toSavePayload(lane.rollback);
  const { day, contested } = replayEdits(
    replayEdits(body, built, held.body).day,
    replayEdits(body, built, held.base ?? toSavePayload(undefined)).day,
    body,
  );

  return { date: key, body: { ...day, version: contested ? held.body.version : body.version }, queuedAt, base: held.base };
}

async function refused(
  key: string,
  lane: Lane,
  newest: DaySave,
  error: unknown,
  quietConflict: boolean,
): Promise<SaveOutcome> {
  refusals.set(key, error);

  // Another device got there first.
  if (isConflict(error)) {
    if (quietConflict) {
      rollBack(key, lane.rollback);
      statusOf(key, null);

      return 'conflict';
    }

    // Said before the load, which leaves a date under a conflict as the server
    // has it: that is the side the person is being shown.
    statusOf(key, null);
    set({ conflict: { date: key, mine: newest, queuedAt: lane.carries, typedOn: toSavePayload(lane.rollback) } });
    await loadGrid();
    set((state) =>
      state.conflict?.date === key
        ? { conflict: { ...state.conflict, askedOn: state.days.get(key)?.version } }
        : state,
    );

    return 'conflict';
  }

  // A connection failure is not the user's mistake, and their day is not
  // theirs to lose: it goes to the queue and the cell keeps what they typed.
  if (isOffline(error)) {
    const pending = queueEntry(key, newest, lane, (await offlineQueue.all()).find((item) => item.date === key));

    if (await offlineQueue.put(pending)) {
      // Never landed, so undo goes out on the version the page holds then, and
      // takes the queued copy with it.
      rememberEdit(lane);
      statusOf(key, 'queued');
      // On the store too: each later save is built from there and sent whole,
      // and landing or queueing one that lacks this would lose it. Not under a
      // question still open on this date, though, where the store is the other
      // side as the person is being shown it. The question takes this instead,
      // or answering it would answer with what this save has just replaced.
      set((state) =>
        state.conflict?.date === key
          ? { conflict: { ...state.conflict, mine: pending.body, queuedAt: pending.queuedAt, typedOn: undefined } }
          : {
              days: new Map(state.days).set(key, {
                ...layOver(key, state.days.get(key), pending.body),
                queued_at: pending.queuedAt,
              }),
            },
      );
      // Counted from the queue, which holds one entry per date however many
      // times a date was saved into it.
      set({ pendingOffline: (await offlineQueue.all()).length });

      if (askedToWait(error)) resendAfter(error.retryAfter);

      return 'queued';
    }

    // The browser refused to hold it — private browsing does. Say so and
    // put the cell back, rather than leave the day looking saved.
  }

  // A queued copy the server will never take stays for its owner to see, and
  // stops going out on every page load: only a retry by hand sends it again.
  if (lane.carries !== undefined && turnedDown(error)) {
    const queued = (await offlineQueue.all()).find((item) => item.date === key);

    if (queued?.queuedAt === lane.carries && queued.dead !== true) await offlineQueue.put({ ...queued, dead: true });
  }

  rollBack(key, lane.rollback);
  statusOf(key, 'failed');

  const message = apiErrorMessage(error);

  set((state) => ({ error: message, dayErrors: new Map(state.dayErrors).set(key, message) }));

  return 'failed';
}

export interface RewriteOptions {
  undoable?: boolean;
  /** Decides from the server's word or not at all: where it cannot be asked the write waits, instead of acting on the held copy. */
  freshOnly?: boolean;
}

/** What became of rewriting a day: `left` where the change decided against writing, `unread` where nothing could be read to change. */
export type RewriteOutcome = SaveOutcome | 'left' | 'unread';

/**
 * Reads a day, changes it, writes it back on the version it read, for the
 * writes the app makes by itself: the store's copy may be hours old, and a day
 * is always sent whole. `change` answers false to leave the day as it is. It is
 * given `day` as the server said it, which is what decides whether the shift is
 * still there to write on, and `built`, the same with whatever is queued replayed
 * in, which is what the payload came from. A day that moved between the read and
 * the write is read once more rather than given up on.
 */
export async function rewriteDay(
  key: string,
  change: (payload: DaySave, day: CalendarDayData | undefined, built: CalendarDayData | undefined) => boolean,
  { undoable = false, freshOnly = false }: RewriteOptions = {},
): Promise<RewriteOutcome> {
  for (let attempt = 0; ; attempt += 1) {
    let day: CalendarDayData | undefined;
    let pending: PendingDay | undefined;

    try {
      let before: number;

      // Asked after the read too: a save that opened meanwhile makes what was
      // read out of date, even one already answered, and if it is still out
      // its version would carry this write straight over it.
      do {
        await daySettled(key);
        before = opened;
        ({ day, pending } = await readDay(key));
      } while (lanes.has(key) || opened !== before);
    } catch (error) {
      day = get().days.get(key);
      pending = undefined;

      // What waits in the queue for this read goes again by itself.
      if (askedToWait(error)) resendAfter(error.retryAfter);

      if (freshOnly) return 'unread';

      // Nothing to build on, and a blank day sent whole wipes the real one.
      if (day === undefined) {
        set({ error: apiErrorMessage(error) });

        return 'unread';
      }
    }

    // A queued edit rides along only where it takes nothing from this read. One
    // that would is the person's to settle, and waits in the queue to be asked.
    const queued = pending === undefined ? undefined : laidOver(key, day, pending);
    const rides = queued !== undefined && !queued.contested;
    const built = rides ? queued.day : day;
    const payload = rides ? queued.edits : toSavePayload(day);

    if (!change(payload, day, built)) {
      const shown = queued?.day ?? day;

      if (shown !== undefined) takeIn(shown);

      return 'left';
    }

    const outcome = await saveDay(
      key,
      { ...payload, version: day?.version ?? 0 },
      { undoable, builtOn: built, quietConflict: freshOnly || attempt === 0 },
    );

    if (outcome !== 'conflict' || attempt > 0) return outcome;
  }
}

/**
 * One date of a stroke written as a whole day instead: built on the day the
 * page shows, or on the one `shown` holds for it, and sent down the date's lane
 * on that day's version, like a save from the day panel. With no network, or
 * over a limit, it goes into the offline queue with everything else that is
 * waiting, and out with it under the same rules once the server answers.
 * `change` answers false where the day is already as asked. A date outside the
 * grid is `unread`: the page knows nothing of it, and a blank day sent whole
 * would wipe it.
 */
async function writeByDay(
  date: string,
  change: (payload: DaySave) => boolean,
  shown?: ReadonlyMap<string, CalendarDayData | undefined>,
): Promise<RewriteOutcome> {
  await daySettled(date);

  const day = dayBefore(date, shown);
  const { from, to } = gridRange();

  // Inside the grid a date with no day is one the read found empty.
  if (day === undefined && (date < from || date > to)) return 'unread';

  const payload = toSavePayload(day);

  if (!change(payload)) return 'left';

  refusals.delete(date);

  // Built on the day as shown, not on the stroke the page has already drawn
  // over it: that is what a refusal puts back, and what the queued copy
  // counts its edit from, so a copy that meets a newer day carries the stroke.
  return saveDay(date, { ...payload, version: day?.version ?? 0 }, { undoable: false, builtOn: day ?? blankDay(date) });
}

/**
 * The day a stroke is built on: as the page showed it before the stroke was
 * drawn over it, from `shown`, unless a save has moved the date on since. A
 * save that landed, or a queued copy that went out, while the stroke waited
 * for the date's lane leaves the store on another version or without the copy,
 * and the snapshot built on would be refused as somebody else's edit.
 */
function dayBefore(date: string, shown: ReadonlyMap<string, CalendarDayData | undefined> | undefined): CalendarDayData | undefined {
  const now = get().days.get(date);

  if (shown?.has(date) !== true) return now;

  const then = shown.get(date);
  const moved = now !== undefined && ((now.version ?? 0) !== (then?.version ?? 0) || now.queued_at !== then?.queued_at);

  return moved ? now : then;
}

/** A template as a fresh shift on a day, the way the server's stroke puts it on. */
function entryFor(template: ShiftTemplate, date: string): ShiftRecord {
  return toSavePayload({ ...blankDay(date), shifts: [placeholderFor(template, date)] }).shifts[0];
}

/** Sends everything waiting, oldest first. A date that cannot go holds up no other; only a dead network or a server asking for a pause ends the run. A copy the server turned down for good goes only when the person asks, `byHand`. */
export async function flushOffline({ byHand = false }: { byHand?: boolean } = {}): Promise<void> {
  const pending = await offlineQueue.all();
  let sent = 0;

  // A save that lands looks here before it tidies the queue up.
  set({ pendingOffline: pending.length });

  for (const { date, dead } of [...pending].sort((a, b) => a.queuedAt - b.queuedAt)) {
    if (dead === true && !byHand) continue;

    const outcome = await sendQueuedDay(date);

    if (outcome === 'landed') sent += 1;
    if (outcome === 'queued' || outcome === 'unread') break;
  }

  const left = await offlineQueue.all();

  for (const { date, dead } of left) {
    if (!get().dayStatus.has(date) && get().conflict?.date !== date) statusOf(date, dead === true ? 'failed' : 'queued');
  }

  set({ pendingOffline: left.length });

  // Each save that landed has already asked for the money.
  if (sent > 0) void loadGrid();
}

/** Sends one date's queued copy down its lane, so nothing typed meanwhile goes out beside it. */
async function sendQueuedDay(date: string): Promise<RewriteOutcome> {
  await daySettled(date);

  const entry = (await offlineQueue.all()).find((item) => item.date === date);

  // Said already by a save built on it, or about to be.
  if (entry === undefined || lanes.has(date)) return 'left';

  const outcome = await saveDay(date, entry.body, {
    undoable: false,
    quietConflict: true,
    builtOn: { ...(get().days.get(date) ?? blankDay(date)), queued_at: entry.queuedAt },
  });

  return outcome === 'conflict' ? replayQueuedDay(date) : outcome;
}

/** A queued copy whose version has gone: what it changed goes over the day as it stands. Where both sides changed one thing the person is asked, as they are for a save of their own. */
async function replayQueuedDay(date: string): Promise<RewriteOutcome> {
  let read: Awaited<ReturnType<typeof readDay>>;

  try {
    read = await readDay(date);
  } catch (error) {
    if (askedToWait(error)) resendAfter(error.retryAfter);

    return 'unread';
  }

  if (read.pending === undefined) return 'left';

  const { edits, contested } = laidOver(date, read.day, read.pending);

  if (!contested) {
    return rewriteDay(date, (_payload, _day, built) => built?.queued_at !== undefined, { freshOnly: true });
  }

  // One at a time: the next date's turn comes once this one is answered. It
  // stays queued until then, since the answer may never come from this tab.
  if (get().conflict === null) {
    rollBack(date, read.day);
    statusOf(date, null);
    set({
      conflict: {
        date,
        mine: { ...edits, version: read.pending.body.version },
        queuedAt: read.pending.queuedAt,
        askedOn: read.day?.version ?? 0,
      },
    });
  }

  return 'left';
}

/** Takes a queued copy out once nothing is left in it to go. */
async function dropQueuedDay(date: string): Promise<void> {
  await offlineQueue.remove(date);
  set({ pendingOffline: (await offlineQueue.all()).length });
}

/** The person kept the other side of a queued copy. What both sides changed goes that way and no more: the rest of the copy has no quarrel with anybody, and for a finish it is the only record left, the clock having stopped. A day that cannot be read leaves it waiting, to be asked about again. */
async function yieldQueuedDay(date: string): Promise<void> {
  let read: Awaited<ReturnType<typeof readDay>>;

  try {
    read = await readDay(date);
  } catch {
    statusOf(date, 'queued');

    return;
  }

  const { day, pending } = read;

  if (pending === undefined) return;

  const now = toSavePayload(day);
  const { day: edits, moved } = replayEdits(pending.body, baseOf(pending, day, now), now, true);

  if (!moved) {
    await dropQueuedDay(date);

    return;
  }

  await offlineQueue.put({ ...pending, body: { ...edits, version: day?.version ?? 0 }, base: now });
}

/** The person kept their side of a queued copy. The answer may have stood open while the day moved on, and it speaks for what both sides changed and no more: the copy goes over the day as it stands, that going its way. A day that cannot be read sends what the person was shown, on the version it was shown against, so that a move since is refused instead of overwritten. */
async function insistQueuedDay({ date, mine, queuedAt, askedOn, typedOn }: DayConflict): Promise<void> {
  let read: Awaited<ReturnType<typeof readDay>>;

  try {
    await daySettled(date);
    read = await readDay(date);
  } catch {
    await saveDay(
      date,
      { ...mine, version: askedOn ?? mine.version },
      { builtOn: { ...(get().days.get(date) ?? blankDay(date)), queued_at: queuedAt } },
    );

    return;
  }

  const { day, pending } = read;

  // Said already, and nothing was typed on top of it.
  if (pending === undefined && typedOn === undefined) return;

  const now = toSavePayload(day);
  const queued = pending === undefined ? now : replayEdits(pending.body, baseOf(pending, day, now), now).day;
  const edits = typedOn === undefined ? queued : replayEdits(mine, typedOn, queued).day;

  await saveDay(
    date,
    { ...edits, version: day?.version ?? 0 },
    { builtOn: { ...(day ?? blankDay(date)), queued_at: pending?.queuedAt ?? queuedAt } },
  );
}

/**
 * Puts templates on a run of dates, or takes them off, by the server's own
 * stroke, and shows it at once on the days the page holds. One step of undo
 * takes back every template and touches only the dates each changed.
 */
async function paint(label: string, groups: { template: ShiftTemplate; dates: string[] }[], mode: 'add' | 'remove'): Promise<void> {
  const keys = groups.flatMap((group) => group.dates);

  if (keys.length === 0) return;

  const before = new Map(keys.map((key) => [key, get().days.get(key)]));
  const { from, to } = gridRange();

  set((state) => {
    const next = new Map(state.days);

    for (const { template, dates } of groups) {
      for (const key of dates) {
        const day = next.get(key);

        // Outside the grid the page keeps no days, and starts none here.
        if (day === undefined && (key < from || key > to)) continue;

        const current = day?.shifts ?? [];

        next.set(key, {
          ...(day ?? blankDay(key)),
          shifts:
            mode === 'add'
              ? current.some((entry) => entry.shift_id === template.id)
                ? current
                : [...current, placeholderFor(template, key)]
              : current.filter((entry) => entry.shift_id !== template.id),
        });
      }
    }

    return { days: next, saving: true, error: null };
  });

  const back: Action[] = [];
  let ok = true;

  for (const { template, dates } of groups) {
    const done = await strike({ kind: 'stroke', templateId: template.id, dates, mode }, undefined, before);

    if (done.back !== undefined) back.unshift(done.back);

    if (!done.ok) {
      ok = false;
      break;
    }
  }

  // Where the server said no, the page goes back to what it showed until the
  // read below. Not on a date that went through, or that waits in the queue:
  // with no network the read below keeps the page as it is.
  if (!ok) {
    const went = new Set(back.flatMap((action) => (action.kind === 'stroke' ? action.dates : [])));

    set((state) => {
      const next = new Map(state.days);

      for (const [key, day] of before) {
        // A date put to the person shows the other side, as the question reads it.
        if (lanes.has(key) || went.has(key) || state.conflict?.date === key) continue;
        if (day === undefined) next.delete(key);
        else next.set(key, day);
      }

      return { days: next };
    });
  }

  rememberStep(label, back);
  set({ saving: lanes.size > 0 });
  reload();
}

/**
 * The brush: one template over the dates a press covers. It goes by the day
 * that was pressed, which is on screen: where that day shows the template the
 * stroke takes it off every date, and otherwise puts it on. The other dates are
 * never asked of the store, which knows nothing of a date outside the grid.
 */
export async function applyToDates(keys: string[], template: ShiftTemplate, pressed: string | undefined = keys[0]): Promise<void> {
  const shown = pressed === undefined ? undefined : get().days.get(pressed);
  const mode = shown?.shifts.some((entry) => entry.shift_id === template.id) === true ? 'remove' : 'add';

  await paint('Painted shifts', [{ template, dates: keys }], mode);
}

/** The dates grouped by which template the weekly pattern puts on them. A weekday with nothing assigned is left alone rather than cleared. */
function byPattern(keys: string[]): { template: ShiftTemplate; dates: string[] }[] {
  const groups = new Map<number, { template: ShiftTemplate; dates: string[] }>();

  for (const key of keys) {
    const template = patternTemplateFor(key);

    if (template === null) continue;

    const group = groups.get(template.id);

    if (group === undefined) groups.set(template.id, { template, dates: [key] });
    else group.dates.push(key);
  }

  return [...groups.values()];
}

/** The brush in pattern mode: like the brush, it goes by the day pressed, and takes the pattern off where that day already carries its own. */
export async function paintPattern(keys: string[], pressed: string | undefined = keys[0]): Promise<void> {
  const own = pressed === undefined ? null : patternTemplateFor(pressed);
  const carried = own !== null && get().days.get(pressed as string)?.shifts.some((entry) => entry.shift_id === own.id) === true;

  await paint('Painted shifts', byPattern(keys), carried ? 'remove' : 'add');
}

/** «Weekly pattern → Fill»: puts the pattern on the dates that lack it, and never takes anything off, so filling it again changes nothing. */
export function fillPattern(keys: string[]): Promise<Placed> {
  const entries = byPattern(keys).flatMap(({ template, dates }) => dates.map((date) => ({ date, templateId: template.id })));

  return placeShifts(entries, 'Painted shifts');
}

/** Same colour, whatever the case it was written in. */
const sameColour = (one: string | null, two: string | null): boolean => (one ?? '').toLowerCase() === (two ?? '').toLowerCase();

/** Colours days, after asking the server what colour each has: undo puts those back, and only on the days that changed. */
async function colourOver(label: string, wanted: DayColour[]): Promise<void> {
  // The last word on a date stands.
  const days = [...new Map(wanted.map((item) => [item.date, item])).values()].sort((one, two) => one.date.localeCompare(two.date));

  if (days.length === 0) return;

  set({ saving: true, error: null });

  let had: Map<string, string | null>;

  try {
    const read = await calendarApi.days(days[0].date, days[days.length - 1].date, { fresh: true });

    had = new Map(read.days.map((day) => [day.date, day.colour ?? null]));

    // A day whose edit waits in the queue is the copy's colour, not the
    // server's: the copy goes out after, and what the person sees and undo
    // puts back is the copy's. Measured by the server, a colour the copy took
    // off would read as already there, and nothing would be written.
    for (const { date } of days) {
      const held = get().days.get(date);

      if (held?.queued_at !== undefined) had.set(date, held.colour ?? null);
    }
  } catch (error) {
    // The colours to put back would be a guess.
    if (!noNetwork(error)) {
      set({ saving: lanes.size > 0, error: apiErrorMessage(error) });

      return;
    }

    // Unless there is no network to ask: then the page's own days are the
    // ones the colours go onto, through the queue, and undo puts back what
    // they showed. A date the page does not hold is refused on the way.
    had = new Map(days.map(({ date }) => [date, get().days.get(date)?.colour ?? null]));
  }

  const changing = days.filter(({ date, colour: value }) => !sameColour(had.get(date) ?? null, value));
  const { back } = await colour({
    kind: 'colour',
    days: changing,
    was: changing.map(({ date }) => ({ date, colour: had.get(date) ?? null })),
  });

  if (back !== undefined) rememberStep(label, [back]);

  set({ saving: lanes.size > 0 });
}

/** Colours a set of days in one stroke, optimistically. */
export function paintColour(keys: string[], value: string | null): Promise<void> {
  return colourOver(
    'Coloured days',
    keys.map((date) => ({ date, colour: value })),
  );
}

/** Lays a saved scheme over a stretch of dates. */
export function applyScheme(scheme: ColourScheme, keys: string[]): Promise<void> {
  return colourOver(
    'Applied a colour scheme',
    keys.flatMap((date) => {
      const value = schemeColourFor(scheme, date);

      return value === undefined ? [] : [{ date, colour: value }];
    }),
  );
}

/** Repeats the shifts of the week before the selected one onto it. The week before is read from the server, since the week view never loads it, and nothing on this week is taken off. */
export async function copyPreviousWeek(): Promise<void> {
  const anchor = get().selectedDate ?? todayKey();
  const target = weekBounds(anchor);
  const source = weekBounds(shiftDays(target.from, -7));

  const targetDays = keysBetween(target.from, target.to);
  const sourceDays = keysBetween(source.from, source.to);

  let read: DaysResponse;

  try {
    read = await calendarApi.days(source.from, source.to, { fresh: true });
  } catch (error) {
    set({ error: apiErrorMessage(error) });

    return;
  }

  const templates = new Map(get().templates.map((item) => [item.id, item]));
  const entries = sourceDays.flatMap((key, index) =>
    (read.days.find((day) => day.date === key)?.shifts ?? []).flatMap((entry) => {
      const template = templates.get(entry.shift_id);

      return template === undefined || template.archived ? [] : [{ date: targetDays[index], templateId: entry.shift_id }];
    }),
  );

  if (entries.length === 0) {
    set({ error: 'The week before this one has no shifts to copy.' });

    return;
  }

  await placeShifts(entries, 'Painted shifts');
}

// ==== Catalogue writes ====

function replace<T extends { id: number }>(list: T[], item: T): T[] {
  const index = list.findIndex((existing) => existing.id === item.id);

  if (index === -1) return [...list, item];

  const next = [...list];

  next[index] = item;

  return next;
}

/**
 * Carries a shift from one day to another. Both days are read for it and
 * written on the version read, so what another device put on either stays,
 * and a day that keeps changing under it is put to the person. A move takes
 * the whole record along: the hours worked, the takings, the covers, the
 * section. A copy is a second evening and takes only whether it was worked and
 * whether it needs cover. The shift leaves its day only once it has landed on
 * the other.
 *
 * The record is taken with whatever waits in the offline queue for its day laid
 * over it, the way the day itself is written once the shift leaves it: hours
 * typed without a network are on the shift in the queue and nowhere else, and
 * the day left behind is written without the shift.
 */
async function carry(from: string, to: string, shiftId: number, copy: boolean): Promise<Done> {
  const again: CarryAction = { kind: 'carry', from, to, shiftId };
  let record: ShiftRecord | undefined;

  try {
    await daySettled(from);

    const { day, pending } = await readDay(from);
    const queued = pending === undefined ? undefined : laidOver(from, day, pending);
    // A queued copy at odds with the server is the person's to settle; until
    // then the day goes by what the server says, as it does in rewriteDay.
    const payload = queued !== undefined && !queued.contested ? queued.edits : toSavePayload(day);

    record = payload.shifts.find((entry) => entry.shift_id === shiftId);
  } catch (error) {
    set({ error: apiErrorMessage(error) });

    return mayGoThrough(error) ? { ok: false, rest: again } : { ok: false };
  }

  // Taken off on another device since it was picked up.
  if (record === undefined) return { ok: false };

  const carried: ShiftRecord = copy ? { shift_id: shiftId, worked: record.worked, needs_cover: record.needs_cover } : { ...record };
  let there = false;

  refusals.delete(to);

  const landed = await rewriteDay(to, (payload) => {
    there = payload.shifts.some((entry) => entry.shift_id === shiftId);

    if (there) return false;

    payload.shifts.push(carried);

    return true;
  });

  if (there) {
    // Dropped onto it, one of the two records would have to go.
    set({ error: 'That day already has this shift.' });

    return { ok: false };
  }

  if (landed === 'conflict') return { ok: false };
  if (landed === 'failed') return afterFailed(to, again);
  if (landed !== 'landed' && landed !== 'queued') return { ok: false, rest: again };

  const lifted: Action = { kind: 'stroke', templateId: shiftId, dates: [to], mode: 'remove' };

  if (copy) return { ok: true, back: lifted };

  refusals.delete(from);

  const left = await rewriteDay(from, (payload) => {
    const before = payload.shifts.length;

    payload.shifts = payload.shifts.filter((entry) => entry.shift_id !== shiftId);

    return payload.shifts.length !== before;
  });

  // Still on the day it came from: undo takes off the one put on, and what is
  // left to do is to take it off there. Carried again, it would find itself
  // already on the other day and stop.
  if (left === 'conflict') return { ok: false, back: lifted };
  if (left !== 'landed' && left !== 'queued' && left !== 'left') {
    const lift: Action = { kind: 'stroke', templateId: shiftId, dates: [from], mode: 'remove' };

    return { ...(left === 'failed' ? afterFailed(from, lift) : { ok: false, rest: lift }), back: lifted };
  }

  return { ok: true, back: { kind: 'carry', from: to, to: from, shiftId } };
}

/** Carries one shift from a day to another — the drag-and-drop write. */
export async function moveShift(from: string, to: string, shiftId: number, copy: boolean): Promise<void> {
  if (from === to) return;

  set({ saving: true, error: null });

  const { ok, back } = await carry(from, to, shiftId, copy);

  if (back !== undefined) rememberStep(copy ? 'Copied a shift' : 'Moved a shift', [back]);

  set({ saving: lanes.size > 0 });

  // What the page showed was not what the server had.
  if (!ok) void loadGrid();
}

/** What became of a run of placements, each of them counted once. */
export interface Placed {
  /** Was not there, and is now. */
  added: number;
  /** Left as it stood: it was there already. */
  already: number;
  /** Not written: the calendar could not be read, or the server said no. */
  failed: number;
}

/** An entry in somebody's calendar file that is not work: one day, a name, and hours or none. */
export interface EventPlacement {
  name: string;
  date: string;
  /** "HH:mm", or null where it takes the whole day. */
  start: string | null;
  end: string | null;
}

/** As many dates as the server takes in one stroke. */
const STROKE_DATES = 400;

/**
 * The day a stroke left behind, built on the day as it stood before: with the
 * shift on it or off it, and on the version the stroke moved it to. The answer
 * to a stroke does not name what else is on its days, so the rest is carried
 * over from that copy.
 *
 * Null where the stroke is not all that moved the day, which is anything but
 * one version on from the copy: somebody else has written there too, and what
 * they wrote is not known here. Null as well for a template the page does not
 * know and cannot show.
 */
function afterStroke(
  before: CalendarDayData,
  version: number | undefined,
  templateId: number,
  mode: 'add' | 'remove',
): CalendarDayData | null {
  if (version !== (before.version ?? 0) + 1) return null;

  const rest = before.shifts.filter((entry) => entry.shift_id !== templateId);

  if (mode === 'remove') return { ...before, version, shifts: rest };

  const template = get().templates.find((item) => item.id === templateId);

  return template === undefined ? null : { ...before, version, shifts: [...rest, placeholderFor(template, before.date)] };
}

/**
 * Lets days a stroke left behind into the page, ahead of the read that follows.
 * The shift and the new version go in together or not at all: a day saved
 * whole in that moment goes out as the page holds it, and on the new version
 * without the shift it would be let through and take the shift straight off.
 */
function showStruck(days: CalendarDayData[]): void {
  const { from, to } = gridRange();

  set((state) => {
    const next = new Map(state.days);

    for (const day of days) {
      const held = next.get(day.date);

      // Outside the grid the page keeps no days, and starts none here.
      if (held === undefined && (day.date < from || day.date > to)) continue;
      // A save on its way, or an edit still waiting for the network, is the day's to settle.
      if (lanes.has(day.date) || held?.queued_at !== undefined) continue;

      next.set(day.date, day);
    }

    return { days: next };
  });
}

/**
 * Puts shifts and events on the calendar where they are not yet, and does
 * nothing else: the write path of the imports and the generators.
 *
 * What is there already is asked of the server, never of the store. The store
 * holds the grid on screen and the clock's two days, so a date outside it reads
 * as empty whatever is on it: a choice made from that turns on which month is
 * open, and a day built from that and saved whole takes its shifts, its takings
 * and its note with it. The shift goes on by the server's own stroke for the
 * same reason. It adds to the day as it stands and has no way to take anything
 * off, so the same run again changes nothing.
 */
export async function placeOnCalendar(
  entries: { date: string; templateId: number }[],
  items: EventPlacement[],
  label = 'Imported shifts',
): Promise<{ shifts: Placed; events: Placed }> {
  const shifts: Placed = { added: 0, already: 0, failed: 0 };
  const events: Placed = { added: 0, already: 0, failed: 0 };
  const dates = [...entries, ...items].map((item) => item.date).sort();

  if (dates.length === 0) return { shifts, events };

  set({ saving: true, error: null });

  let standing: DaysResponse;

  try {
    // A save still on its way would be answered on a version the stroke below has moved.
    await Promise.all([...new Set(entries.map((entry) => entry.date))].map(daySettled));

    standing = await calendarApi.days(dates[0], dates[dates.length - 1], { fresh: true });
  } catch (error) {
    // Nothing goes out on a guess at what is there: the guess is what used to
    // cost a day. Without a network, shifts alone go onto the days the page
    // holds, day by day through the queue, each on the version it showed, so
    // a day that moved meanwhile is replayed or asked about, never written
    // over. An event has no queue to wait in.
    if (!noNetwork(error) || items.length > 0) {
      set({ saving: false, error: apiErrorMessage(error) });

      return { shifts: { ...shifts, failed: entries.length }, events: { ...events, failed: items.length } };
    }

    standing = { ...EMPTY_SUMMARY, days: [...get().days.values()] };
  }

  const read = new Map(standing.days.map((day) => [day.date, day]));

  // A day whose edit waits in the queue is the copy, not what the server has:
  // the copy goes out after, whole. Measured by the server, a shift the copy
  // took off would read as there already and never be put back; and the
  // server's stroke would land under the copy, which then takes it off again.
  // Such a date goes day by day, on the copy, like the brush's.
  const waiting = new Set<string>();

  for (const [date, held] of get().days) {
    if (held.queued_at === undefined) continue;

    waiting.add(date);
    read.set(date, held);
  }

  /** Per template, the dates that lack it, with how many times each was named. */
  const missing = new Map<number, Map<string, number>>();

  for (const { date, templateId } of entries) {
    if (read.get(date)?.shifts.some((entry) => entry.shift_id === templateId) === true) {
      shifts.already += 1;

      continue;
    }

    const wanted = missing.get(templateId) ?? new Map<string, number>();

    wanted.set(date, (wanted.get(date) ?? 0) + 1);
    missing.set(templateId, wanted);
  }

  const strokes: Action[] = [];
  /** Why a day was left out without a network: said once the rest are through, since each save clears the page's alert as it starts. */
  let missed: unknown;

  for (const [templateId, wanted] of missing) {
    const lacking = [...wanted.keys()].sort();
    const byDay = lacking.filter((date) => waiting.has(date));
    const stroked = lacking.filter((date) => !waiting.has(date));
    /** Why the server could not be asked, where that sent the rest day by day. */
    let unreachable: unknown;

    for (let at = 0; at < stroked.length; at += STROKE_DATES) {
      const run = stroked.slice(at, at + STROKE_DATES);
      const named = run.reduce((sum, date) => sum + (wanted.get(date) ?? 0), 0);
      let painted: Awaited<ReturnType<typeof calendarApi.bulk>>;

      // Only the request itself decides whether there was a network: the
      // dates of a stroke that landed are never written again day by day.
      try {
        painted = await calendarApi.bulk(run, templateId, 'add');
      } catch (error) {
        if (!noNetwork(error)) {
          shifts.failed += named;
          set({ error: apiErrorMessage(error) });

          continue;
        }

        // No network: each day left goes whole through the queue instead.
        unreachable = error;
        byDay.push(...stroked.slice(at));

        break;
      }

      const left: CalendarDayData[] = [];
      const added: string[] = [];

      for (const { date, version, changed } of painted) {
        // Put there by another device since the read: not this run's to count,
        // nor its undo's to take off. An older server does not say.
        if (changed === false) continue;

        added.push(date);

        // No row in a read that covered the date is a day with nothing on it yet.
        const after = afterStroke(read.get(date) ?? blankDay(date), version, templateId, 'add');

        if (after === null) continue;

        // For the page, and for another template's stroke over the same day to build on.
        read.set(date, after);
        left.push(after);
      }

      showStruck(left);

      if (added.length > 0) strokes.push({ kind: 'stroke', templateId, dates: added, mode: 'remove' });

      shifts.added += added.length;
      // A day takes a template once, however many times the file names it.
      shifts.already += named - added.length;
    }

    const template = get().templates.find((item) => item.id === templateId);
    const added: string[] = [];

    for (const date of byDay.sort()) {
      const times = wanted.get(date) ?? 0;
      const outcome =
        template === undefined
          ? 'unread'
          : await writeByDay(date, (payload) => {
              if (payload.shifts.some((entry) => entry.shift_id === templateId)) return false;

              payload.shifts.push(entryFor(template, date));

              return true;
            });

      if (outcome === 'landed' || outcome === 'queued') {
        added.push(date);
        shifts.added += 1;
        shifts.already += times - 1;
      } else if (outcome === 'left') {
        shifts.already += times;
      } else {
        shifts.failed += times;

        // A refusal has said its own word already.
        if (outcome === 'unread' && unreachable !== undefined) missed = unreachable;
      }
    }

    if (added.length > 0) strokes.push({ kind: 'stroke', templateId, dates: added, mode: 'remove' });
  }

  // An event is known by its day, its name and its hours. One that runs over
  // several days under the same name is somebody's leave, not this evening.
  const mark = (name: string, date: string, start: string | null, end: string | null) =>
    JSON.stringify([date, name.trim(), start ?? null, end ?? null]);
  const known = new Set(
    standing.events
      .filter((event) => event.start_date === event.end_date)
      .map((event) => mark(event.name, event.start_date, event.start_time, event.end_time)),
  );

  for (const item of items) {
    const key = mark(item.name, item.date, item.start, item.end);

    if (known.has(key)) {
      events.already += 1;

      continue;
    }

    try {
      await calendarApi.createEvent({
        name: item.name,
        symbol: null,
        colour: '#64748b',
        start_date: item.date,
        end_date: item.date,
        start_time: item.start,
        end_time: item.end,
        note: null,
        kind: 'ordinary',
        cost: 0,
      });
      known.add(key);
      events.added += 1;
    } catch (error) {
      events.failed += 1;
      set({ error: apiErrorMessage(error) });
    }
  }

  rememberStep(label, strokes);

  set(missed === undefined ? { saving: false } : { saving: false, error: apiErrorMessage(missed) });

  // Read again wherever something was sent, refused or not. A write can land
  // and lose its answer on the way back: counted here as failed, it is found
  // standing by the next run, which then adds nothing and would leave the grid
  // showing the day without it.
  if (shifts.added + shifts.failed + events.added + events.failed > 0) reload();

  return { shifts, events };
}

/** Puts templates on the days that lack them: a generated rota, a draft turned into a plan, a rota read off a photo. */
export async function placeShifts(entries: { date: string; templateId: number }[], label?: string): Promise<Placed> {
  return (await placeOnCalendar(entries, [], label)).shifts;
}

/** Removes every shift from the days the person was shown with shifts on, by the server's own strokes: tips, sales, notes and colour stay as the server has them. Undo puts each shift back as it stood. */
export async function clearShifts(keys: string[]): Promise<void> {
  const held = get().days;
  // The days the person was shown with shifts on, which is the count they agreed to.
  const dirty = keys.filter((key) => (held.get(key)?.shifts.length ?? 0) > 0).sort();

  if (dirty.length === 0) return;

  set({ saving: true, error: null });

  let read: Map<string, CalendarDayData>;

  try {
    await Promise.all(dirty.map(daySettled));

    const { days } = await calendarApi.days(dirty[0], dirty[dirty.length - 1], { fresh: true });

    read = new Map(days.map((day) => [day.date, day]));
  } catch (error) {
    set({ saving: lanes.size > 0, error: apiErrorMessage(error) });

    return;
  }

  const byTemplate = new Map<number, string[]>();

  for (const date of dirty) {
    for (const { shift_id } of read.get(date)?.shifts ?? []) byTemplate.set(shift_id, [...(byTemplate.get(shift_id) ?? []), date]);
  }

  const back: Action[] = [];

  for (const [templateId, dates] of byTemplate) {
    const done = await strike({ kind: 'stroke', templateId, dates, mode: 'remove' }, read);

    if (done.back !== undefined) back.unshift(done.back);
    if (!done.ok) break;
  }

  rememberStep('Cleared shifts', back);
  set({ saving: lanes.size > 0 });
  reload();
}

export const catalogueActions = {
  async saveShift(request: Parameters<typeof calendarApi.createShift>[0], id: number | null) {
    const template = id === null
      ? await calendarApi.createShift(request)
      : await calendarApi.updateShift(id, request);

    set((state) => ({ templates: replace(state.templates, template) }));

    // Rates feed into every day the template sits on.
    if (id !== null) reload();
  },

  async savePosition(request: Parameters<typeof calendarApi.createSales>[0], id: number | null) {
    const position = id === null
      ? await calendarApi.createSales(request)
      : await calendarApi.updateSales(id, request);

    set((state) => ({ positions: replace(state.positions, position) }));
  },

  async saveLocation(request: Parameters<typeof calendarApi.createLocation>[0], id: number | null) {
    const location = id === null
      ? await calendarApi.createLocation(request)
      : await calendarApi.updateLocation(id, request);

    set((state) => ({ locations: replace(state.locations, location) }));

    // A colour change repaints the calendar, which reads it off the shifts.
    if (id !== null) {
      set({ templates: await calendarApi.shifts() });
      reload();
    }
  },

  async archiveShift(id: number, archived: boolean) {
    if (archived && get().brush?.id === id) set({ brush: null });

    const template = await calendarApi.archiveShift(id, archived);

    set((state) => ({ templates: replace(state.templates, template) }));
  },

  async archivePosition(id: number, archived: boolean) {
    const position = await calendarApi.archiveSales(id, archived);

    set((state) => ({ positions: replace(state.positions, position) }));
  },

  async archiveLocation(id: number, archived: boolean) {
    const location = await calendarApi.archiveLocation(id, archived);

    set((state) => ({ locations: replace(state.locations, location) }));
  },

  async deletePosition(id: number) {
    await calendarApi.deleteSales(id);
    set((state) => ({ positions: state.positions.filter((item) => item.id !== id) }));
  },

  /** `onConflict` fires when the server says templates still use the place (`location.in_use`) — the caller offers detach. */
  async deleteLocation(id: number, detach: boolean, onConflict?: (message: string) => void) {
    try {
      await calendarApi.deleteLocation(id, detach);
      set((state) => ({ locations: state.locations.filter((item) => item.id !== id) }));

      if (detach) {
        set({ templates: await calendarApi.shifts() });
        reload();
      }
    } catch (error) {
      // Only the refusal that says shifts still use the place asks about
      // detaching; any other 409, a write that raced this one, is an error.
      if (error instanceof HttpError && error.code === 'location.in_use' && onConflict) {
        onConflict(error.message);

        return;
      }

      set({ error: apiErrorMessage(error) });
    }
  },

  async saveEventTemplate(request: EventTemplateSave, id: number | null) {
    const saved = id === null
      ? await calendarApi.createEventTemplate(request)
      : await calendarApi.updateEventTemplate(id, request);

    set((state) => ({
      eventTemplates:
        id === null
          ? [...state.eventTemplates, saved]
          : state.eventTemplates.map((item) => (item.id === id ? saved : item)),
    }));
  },

  async archiveEventTemplate(id: number, value: boolean) {
    await calendarApi.archiveEventTemplate(id, value);
    set((state) => ({
      eventTemplates: state.eventTemplates.map((item) =>
        item.id === id ? { ...item, archived: value } : item,
      ),
    }));
  },

  async deleteEventTemplate(id: number) {
    await calendarApi.deleteEventTemplate(id);
    set((state) => ({ eventTemplates: state.eventTemplates.filter((item) => item.id !== id) }));
  },

  /** Puts one palette entry on a run of days — or lifts it off again. */
  async paintEvent(keys: string[], template: EventTemplate) {
    if (keys.length === 0) return;

    const { events } = get();

    for (const key of keys) {
      // Same template on this exact day — matched by template first, and by
      // name for events placed before templates carried ids.
      const already = events.find(
        (item) =>
          item.start_date === key &&
          item.end_date === key &&
          (item.template_id === template.id || (item.template_id == null && item.name === template.name)),
      );

      if (already !== undefined) {
        await catalogueActions.deleteEvent(already.id);

        continue;
      }

      await catalogueActions.saveEvent(
        {
          name: template.name,
          symbol: template.symbol,
          colour: template.colour,
          kind: template.kind,
          start_date: key,
          end_date: key,
          start_time: template.start_time,
          end_time: template.end_time,
          note: null,
          cost: template.cost ?? 0,
          template_id: template.id,
        },
        null,
      );
    }
  },

  async saveEvent(request: EventSave, id: number | null) {
    const event = id === null
      ? await calendarApi.createEvent(request)
      : await calendarApi.updateEvent(id, request);

    set((state) => ({
      events:
        id === null
          ? [...state.events, event]
          : state.events.map((item) => (item.id === id ? event : item)),
    }));
  },

  async deleteEvent(id: number) {
    await calendarApi.deleteEvent(id);
    set((state) => ({ events: state.events.filter((item) => item.id !== id) }));
  },

  async createPayout(request: Parameters<typeof calendarApi.createPayout>[0]) {
    await calendarApi.createPayout(request);
    void loadSummary();
  },

  async updatePayout(id: number, request: Parameters<typeof calendarApi.createPayout>[0]) {
    await calendarApi.updatePayout(id, request);
    void loadSummary();
  },

  async deletePayout(id: number) {
    await calendarApi.deletePayout(id);
    void loadSummary();
  },

  /** Conflict, resolved их way: keep what the map already reloaded. A queued copy gives up only what was contested. */
  async dropConflict() {
    const { conflict } = get();

    set((state) => ({ conflict: null, draftsDropped: state.draftsDropped + 1 }));

    if (conflict?.queuedAt === undefined) return;

    await yieldQueuedDay(conflict.date);
    await flushOffline();
  },

  /** Conflict, put down unanswered. A queued copy is the only place its edit lives, so it stays and is asked about again on the next flush. A panel's draft has nowhere to wait. */
  async leaveConflict() {
    const { conflict } = get();

    if (conflict === null) return;

    if (conflict.queuedAt === undefined) {
      await catalogueActions.dropConflict();

      return;
    }

    set((state) => ({ conflict: null, draftsDropped: state.draftsDropped + 1 }));
    statusOf(conflict.date, 'queued');
    await loadGrid();
  },

  /** Conflict, resolved my way: rewrite mine over the version the person was asked about, so a move since is refused and asked again rather than overwritten. A queued copy goes over a fresh read instead. */
  async overwriteConflict() {
    const { conflict } = get();

    if (conflict === null) return;

    const { date, mine, queuedAt, askedOn } = conflict;

    set({ conflict: null });

    if (queuedAt === undefined) {
      await saveDay(date, { ...mine, version: askedOn ?? mine.version });

      return;
    }

    await insistQueuedDay(conflict);
    await flushOffline();
  },

  /** Wipes the whole payment ledger. The asking-out-loud happens in the UI. */
  async wipePayouts() {
    const { deleted } = await calendarApi.wipePayouts();

    void loadSummary();

    return deleted;
  },
};

// ==== Helpers ====

function blankDay(date: string): CalendarDayData {
  return {
    date,
    version: 0,
    shifts: [],
    sales: [],
    tips: null,
    tips_cash: null,
    tip_pool: null,
    tip_out: 0,
    deductions: 0,
    note: null,
    colour: null,
    below_floor: false,
    hours: 0,
    earned: 0,
    planned: 0,
  };
}

/** A day as it will read once a save lands, for saying so ahead of the server. */
function layOver(key: string, day: CalendarDayData | undefined, body: DaySave): CalendarDayData {
  const { templates, positions } = get();
  const base = day ?? blankDay(key);
  const fine = body.deductions ?? 0;

  return {
    ...base,
    shifts: body.shifts.flatMap((item) => {
      const template = templates.find((entry) => entry.id === item.shift_id);
      const entry =
        base.shifts.find((held) => held.shift_id === item.shift_id) ??
        (template === undefined ? undefined : placeholderFor(template, key));

      if (entry === undefined) return [];

      // A press still on its way is this save's to say now, whichever way it went.
      return [{ ...entry, ...item, break_minutes: item.break_minutes ?? entry.break_minutes, cover_asked: undefined }];
    }),
    sales: body.sales.map((item) => {
      const position = positions.find((entry) => entry.id === item.sales_id);

      return {
        sales_id: item.sales_id,
        name: position?.name ?? '',
        unit_price: position?.price ?? 0,
        percentage: position?.percentage ?? 0,
        earned: 0,
        ...base.sales.find((held) => held.sales_id === item.sales_id),
        quantity: item.quantity,
      };
    }),
    tips: body.tips,
    tips_cash: body.tips_cash,
    tip_pool: body.tip_pool,
    // The meal money stays as it was: only the fine is the save's to change.
    deductions: base.deductions - (fineOf(base) ?? 0) + fine,
    fine,
    deduction_reason: body.deduction_reason ?? null,
    note: body.note,
    colour: body.colour,
  };
}

/** A day read, with what is queued for it replayed over it. */
interface LaidOver {
  day: CalendarDayData;
  /** The same as a payload: `day` drops a shift placed on a template not loaded yet. */
  edits: DaySave;
  contested: boolean;
}

/** What a queued copy was edited on. For one queued before bases were kept: on its own version nothing moved under it, and on another all it can vouch for is the fields it filled in. */
function baseOf(pending: PendingDay, day: CalendarDayData | undefined, now: DaySave): DaySave {
  return pending.base ?? (pending.body.version === day?.version ? now : toSavePayload(undefined));
}

function laidOver(key: string, day: CalendarDayData | undefined, pending: PendingDay): LaidOver {
  const now = toSavePayload(day);
  const { day: edits, contested } = replayEdits(pending.body, baseOf(pending, day, now), now);
  const laid = layOver(key, day, edits);

  return {
    day: {
      ...laid,
      // Left on the copy's own version, so whatever is built on this is refused
      // and the person asked, instead of carried over what the other side said.
      version: contested ? (pending.body.version ?? laid.version) : laid.version,
      queued_at: pending.queuedAt,
    },
    edits,
    contested,
  };
}

/** A day for showing, with what is still queued for it put back: the server has not heard it, and a day read without it would be sent whole without it. Never for deciding on: the read itself says what the day is. */
function withQueued(key: string, day: CalendarDayData | undefined, queued: PendingDay[]): CalendarDayData | undefined {
  // One the server turned down for good is not laid over the day: every save
  // built on it would carry what was turned down and be turned down again.
  const pending = queued.find((item) => item.date === key && item.dead !== true);

  // Put to the person already: what the conflict shows as theirs stays theirs
  // until they answer.
  return pending === undefined || get().conflict?.date === key ? day : laidOver(key, day, pending).day;
}

/** A stand-in entry while the save is in flight. */
function placeholderFor(template: ShiftTemplate, key: string): DayShiftEntry {
  const { start_time, end_time, hours } = hoursOn(template, key);

  return {
    shift_id: template.id,
    name: template.name,
    symbol: template.symbol,
    start_time,
    end_time,
    revenue: null,
    guests: null,
    zone: 'unset' as const,
    revenue_percent: template.revenue_percent,
    colour: template.effective_colour,
    hours,
    earned: 0,
    worked: workedByDefault(template, key, Date.now()),
    needs_cover: false,
    actual_start: null,
    actual_end: null,
    break_minutes: template.break_minutes,
    auto_closed: false,
  };
}
