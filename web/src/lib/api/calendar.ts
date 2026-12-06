'use client';

import { api } from './http';
import {
  BadgeFigures,
  CalendarDayData,
  CalendarEvent,
  DaySave,
  DaysResponse,
  EventSave,
  EventTemplate,
  EventTemplateSave,
  DocumentSave,
  Expense,
  ExpenseKind,
  ExpenseRule,
  ExpenseRuleSave,
  Goal,
  GoalSave,
  MonthlyResponse,
  Payout,
  PayoutCreate,
  PayslipCheck,
  Reconciliation,
  WorkDocument,
  WorkHistory,
  SalesCreate,
  SalesPosition,
  ShiftCreate,
  ShiftTemplate,
  WorkLocation,
  WorkLocationCreate,
} from '../calendar/models';

/** Relative paths: proxied to the API in dev, same origin in prod. */
const API = '/shifter/v1';

/**
 * How long the catalogues are taken as read. They change only when this
 * person changes them, and every write forgets them, so a minute costs
 * nothing in correctness and saves the four reads every page made again as
 * it opened.
 */
export const CATALOGUE_KEEP_MS = 60_000;

export const calendarApi = {
  // The service worker answers from its cache offline, and that copy can
  // predate week_hours.
  shifts: () =>
    api<ShiftTemplate[]>(`${API}/shifts?archived=true`, { keep: CATALOGUE_KEEP_MS }).then((templates) =>
      templates.map((template) => ({ ...template, week_hours: template.week_hours ?? [] })),
    ),
  createShift: (request: ShiftCreate) => api<ShiftTemplate>(`${API}/shifts`, { body: request }),
  updateShift: (id: number, request: ShiftCreate) =>
    api<ShiftTemplate>(`${API}/shifts/${id}`, { method: 'PUT', body: request }),
  archiveShift: (id: number, archived: boolean) =>
    api<ShiftTemplate>(`${API}/shifts/${id}/archived?value=${archived}`, { method: 'POST' }),

  sales: () => api<SalesPosition[]>(`${API}/sales?archived=true`, { keep: CATALOGUE_KEEP_MS }),
  createSales: (request: SalesCreate) => api<SalesPosition>(`${API}/sales`, { body: request }),
  updateSales: (id: number, request: SalesCreate) =>
    api<SalesPosition>(`${API}/sales/${id}`, { method: 'PUT', body: request }),
  archiveSales: (id: number, archived: boolean) =>
    api<SalesPosition>(`${API}/sales/${id}/archived?value=${archived}`, { method: 'POST' }),
  deleteSales: (id: number) => api<void>(`${API}/sales/${id}`, { method: 'DELETE' }),

  days: (
    from: string,
    to: string,
    { base, fresh, signal }: { base?: string; fresh?: boolean; signal?: AbortSignal } = {},
  ) =>
    api<DaysResponse>(
      `${API}/days?from=${from}&to=${to}${base !== undefined && base !== '' ? `&base=${base}` : ''}`,
      { fresh, signal },
    ),
  /**
   * Each month of the run with the totals `/days` gives that month, and the
   * days in brief, in one read: statistics used to ask month by month.
   */
  monthly: (from: string, to: string) => api<MonthlyResponse>(`${API}/days/monthly?from=${from}&to=${to}`),
  /** The figures the badges are measured against, counted by the server over all of time. */
  badges: () => api<BadgeFigures>(`${API}/badges`),
  saveDay: (date: string, request: DaySave) =>
    api<CalendarDayData>(`${API}/days/${date}`, { method: 'PUT', body: request }),
  colourDays: (days: { date: string; colour: string | null }[]) =>
    api<CalendarDayData[]>(`${API}/days/colour`, { body: { days } }),
  /** Every day the stroke reached, each with whether the stroke is what changed it. */
  bulk: (dates: string[], shiftId: number, mode: 'add' | 'remove') =>
    api<(CalendarDayData & { changed?: boolean })[]>(`${API}/days/bulk`, { body: { dates, shift_id: shiftId, mode } }),

  goals: () => api<Goal[]>(`${API}/goals`, { keep: CATALOGUE_KEEP_MS }),
  saveGoal: (request: GoalSave) => api<Goal>(`${API}/goals`, { method: 'PUT', body: request }),
  deleteGoal: (id: number) => api<void>(`${API}/goals/${id}`, { method: 'DELETE' }),

  locations: () => api<WorkLocation[]>(`${API}/locations?archived=true`, { keep: CATALOGUE_KEEP_MS }),
  createLocation: (request: WorkLocationCreate) =>
    api<WorkLocation>(`${API}/locations`, { body: request }),
  updateLocation: (id: number, request: WorkLocationCreate) =>
    api<WorkLocation>(`${API}/locations/${id}`, { method: 'PUT', body: request }),
  archiveLocation: (id: number, archived: boolean) =>
    api<WorkLocation>(`${API}/locations/${id}/archived?value=${archived}`, { method: 'POST' }),
  deleteLocation: (id: number, detach = false) =>
    api<void>(`${API}/locations/${id}?detach=${detach}`, { method: 'DELETE' }),

  schedule: (from: string, to: string) =>
    api<Reconciliation>(`${API}/payouts/schedule?from=${from}&to=${to}`),
  payouts: (from: string, to: string) => api<Payout[]>(`${API}/payouts?from=${from}&to=${to}`),
  createPayout: (request: PayoutCreate) => api<Payout>(`${API}/payouts`, { body: request }),
  updatePayout: (id: number, request: PayoutCreate) =>
    api<Payout>(`${API}/payouts/${id}`, { method: 'PUT', body: request }),
  deletePayout: (id: number) => api<void>(`${API}/payouts/${id}`, { method: 'DELETE' }),
  /** The clean slate: every payment and every period verdict, gone at once. */
  wipePayouts: () => api<{ deleted: number }>(`${API}/payouts`, { method: 'DELETE' }),
  /** A biography made of shifts. Money is off unless asked for. */
  history: (money: boolean) => api<WorkHistory>(`${API}/history?money=${money}`),
  /** The papers without which somebody is not allowed on shift. */
  documents: () => api<WorkDocument[]>(`${API}/documents`),
  saveDocument: (id: number | null, body: DocumentSave) =>
    id === null
      ? api<WorkDocument>(`${API}/documents`, { body })
      : api<WorkDocument>(`${API}/documents/${id}`, { method: 'PUT', body }),
  deleteDocument: (id: number) => api<void>(`${API}/documents/${id}`, { method: 'DELETE' }),
  /** What the work cost — kept apart from fines, and never inside earnings. */
  expenses: (from: string, to: string) =>
    api<Expense[]>(`${API}/expenses?from=${from}&to=${to}`),
  createExpense: (request: {
    date: string;
    amount: number;
    kind: ExpenseKind;
    note: string | null;
    location_id: number | null;
  }) => api<Expense>(`${API}/expenses`, { body: request }),
  deleteExpense: (id: number) => api<void>(`${API}/expenses/${id}`, { method: 'DELETE' }),

  /** Costs that come round, and the occurrences they conjure. */
  expenseRules: () => api<ExpenseRule[]>(`${API}/expenses/rules`),
  createExpenseRule: (request: ExpenseRuleSave) =>
    api<ExpenseRule>(`${API}/expenses/rules`, { body: request }),
  updateExpenseRule: (id: number, request: ExpenseRuleSave) =>
    api<ExpenseRule>(`${API}/expenses/rules/${id}`, { method: 'PUT', body: request }),
  /** One month off, one button. Not an edit to the rule. */
  skipExpense: (id: number, day: string, skipped: boolean) =>
    api<ExpenseRule>(`${API}/expenses/rules/${id}/skip?day=${day}&skipped=${skipped}`, {
      method: 'PUT',
    }),
  deleteExpenseRule: (id: number) =>
    api<void>(`${API}/expenses/rules/${id}`, { method: 'DELETE' }),
  /** One pay period at one place, in the shape a payslip is written in: only what the row it was opened from is paid for. */
  payslipCheck: (location_id: number, on: string, stream = 'all') =>
    api<PayslipCheck>(`${API}/payouts/check?location_id=${location_id}&on=${on}&stream=${stream}`),
  /** Draws a line under one shortfall, or lifts it again with kind: null. */
  settlePeriod: (
    location_id: number,
    period_from: string,
    stream: string,
    kind: 'paid' | 'written-off' | null,
    note: string | null,
  ) =>
    api<void>(`${API}/payouts/settle`, {
      body: { location_id, period_from, stream, kind, note },
    }),

  createEvent: (request: EventSave) => api<CalendarEvent>(`${API}/events`, { body: request }),
  updateEvent: (id: number, request: EventSave) =>
    api<CalendarEvent>(`${API}/events/${id}`, { method: 'PUT', body: request }),
  deleteEvent: (id: number) => api<void>(`${API}/events/${id}`, { method: 'DELETE' }),

  /** The palette for everything on the calendar that is not a shift. */
  eventTemplates: (archived = false) =>
    api<EventTemplate[]>(`${API}/event-templates?archived=${archived}`, { keep: CATALOGUE_KEEP_MS }),
  createEventTemplate: (request: EventTemplateSave) =>
    api<EventTemplate>(`${API}/event-templates`, { body: request }),
  updateEventTemplate: (id: number, request: EventTemplateSave) =>
    api<EventTemplate>(`${API}/event-templates/${id}`, { method: 'PUT', body: request }),
  archiveEventTemplate: (id: number, value: boolean) =>
    api<void>(`${API}/event-templates/${id}/archived?value=${value}`, { method: 'PUT' }),
  deleteEventTemplate: (id: number) =>
    api<void>(`${API}/event-templates/${id}`, { method: 'DELETE' }),
};
