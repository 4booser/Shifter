/**
 * The calendar's contracts: the server's DTOs, generated into
 * shared/api/schema.ts. What is written here is only what the app knows
 * better than the wire does: which words a period, a kind or a zone can be,
 * fields a request may leave out, fields a copy kept on this device from
 * before the server sent them may lack, and fields of this client's own.
 */

import type * as Wire from '@/lib/api/schema';

export type SalaryPeriod = 'hour' | 'day' | 'week' | 'month';

export const SALARY_PERIODS: { value: SalaryPeriod; label: string }[] = [
  { value: 'hour', label: 'Hour' },
  { value: 'day', label: 'Day' },
  { value: 'week', label: 'Week' },
  { value: 'month', label: 'Month' },
];

/** Where a shift's tips come from. */
export type TipSource = 'personal' | 'pool';

/** ShiftDto. */
export interface ShiftTemplate extends Omit<Wire.ShiftDto, 'salary_period' | 'tip_source' | 'paints_day'> {
  salary_period: SalaryPeriod;
  tip_source: TipSource;
  /** Whether a day with this shift paints itself in its colour. */
  paints_day?: boolean;
}

/** One weekday's own hours on a template, "HH:mm". ISO: Monday is 1, Sunday is 7. */
export type WeekHours = Wire.WeekHoursDto;

/** ShiftCreateDto. */
export interface ShiftCreate
  extends Omit<Wire.ShiftCreateDto, 'salary_period' | 'tip_source' | 'paints_day' | 'week_hours' | 'auto_clock'> {
  salary_period: SalaryPeriod;
  tip_source: TipSource;
  /** Whether days carrying this shift take its colour. */
  paints_day?: boolean;
  /** Null or absent leaves them as they are; empty clears them. */
  week_hours?: WeekHours[] | null;
  /** Null or absent leaves it as it is; a new template starts with it on. */
  auto_clock?: boolean | null;
}

export type PayPeriodKind = 'monthly' | 'semimonthly' | 'biweekly' | 'weekly';

export const PAY_PERIODS: { value: PayPeriodKind; label: string }[] = [
  { value: 'monthly', label: 'Monthly' },
  { value: 'semimonthly', label: 'Twice a month' },
  { value: 'biweekly', label: 'Every 2 weeks' },
  { value: 'weekly', label: 'Weekly' },
];

/**
 * A place of work: the server's LocationDto (shared/api/schema.ts), with the
 * periods narrowed to the words this app knows. Two fields stay optional
 * because a page cached before the server had them still reads them: absent
 * premiums_stack counted the old way (the holiday rate replaces the night
 * rate), absent city is unsaid.
 */
export interface WorkLocation
  extends Omit<Wire.LocationDto, 'pay_period' | 'sales_pay_period' | 'premiums_stack' | 'city'> {
  pay_period: PayPeriodKind;
  /** Empty where the sales commission arrives with everything else. */
  sales_pay_period: PayPeriodKind | '';
  /** True: a night hour on a public holiday earns both premiums. */
  premiums_stack?: boolean;
  city?: string;
}

/** What a new place may leave out: the server takes its own defaults. */
type LocationOptional =
  | 'latitude'
  | 'longitude'
  | 'auto_break_after_hours'
  | 'auto_break_minutes'
  | 'minimum_hourly'
  | 'commute_minutes'
  | 'commute_cost';

/** LocationCreateDto. A null currency means "use the app's currency". */
export interface WorkLocationCreate
  extends Omit<Wire.LocationCreateDto, 'pay_period' | 'sales_pay_period' | 'city' | 'premiums_stack' | LocationOptional>,
    Partial<Pick<Wire.LocationCreateDto, LocationOptional>> {
  pay_period: PayPeriodKind;
  /** Empty leaves the commission on the main cycle. */
  sales_pay_period: PayPeriodKind | '';
  /** The city, as its owner names it. Empty/absent means unsaid. */
  city?: string;
  /** Absent keeps what the place has; a new place stacks. */
  premiums_stack?: boolean;
}

/** A place's totals over a range, with the journey counted in where it has one. */
export type LocationTotal = Wire.LocationTotalDto;

/** Something sold for a share: percentage is the percent of the price kept per unit, e.g. 7.5. */
export type SalesPosition = Wire.SalesDto;

export type SalesCreate = Wire.SalesCreateDto;

export type DaySale = Wire.DaySaleDto;

/** Where in the venue a shift was worked. */
export type ShiftZone = 'unset' | 'hall' | 'bar' | 'terrace' | 'banquet' | 'takeaway';

/** Tips and hours in one zone; tips_per_hour is the figure the argument is about. */
export interface ZoneTotal extends Omit<Wire.ZoneTotalDto, 'zone'> {
  zone: ShiftZone;
}

/** DayShiftDto: a shift as placed on a day. Worked false means planned rather than done; actual_start and actual_end are where the recorded clock differs from the plan. */
export interface DayShiftEntry extends Omit<Wire.DayShiftDto, 'zone'> {
  /** Where in the venue. "unset" is an answer: nobody said. */
  zone: ShiftZone;
  /** This client's own: cover asked for here, with the save carrying it not answered yet. Apart from `needs_cover` because a queued save is measured against what the store held, and has to find that it changed. Never from the server, never sent back. */
  cover_asked?: boolean;
}

/** Something that occupies days without being work. */
export type EventKind = 'ordinary' | 'vacation' | 'sick' | 'dayoff';

/** EventDto: dates are inclusive, times null when it lasts all day, repeat_weekdays null for a one-off. */
export interface CalendarEvent extends Omit<Wire.EventDto, 'kind'> {
  /** Leave and sickness leave the pace alone; ordinary events never touched it. */
  kind: EventKind;
}

/** A palette entry for the calendar's non-working side: «английский», «вождение», the gym. */
/** A palette entry for the calendar's non-working side: «английский», «вождение», the gym. A null cost is "not counted", which is not the same as zero. */
export interface EventTemplate extends Omit<Wire.EventTemplateDto, 'kind'> {
  kind: EventKind;
}

export interface EventTemplateSave extends Omit<Wire.EventTemplateSaveDto, 'kind'> {
  kind: EventKind;
}

/** What an event may leave out when saved; client_id is the phone's, for a write sent twice. */
type EventOptional = 'repeat_weekdays' | 'repeat_until' | 'cost' | 'template_id';

export interface EventSave
  extends Omit<Wire.EventSaveDto, 'kind' | 'client_id' | EventOptional>,
    Partial<Pick<Wire.EventSaveDto, EventOptional>> {
  kind: EventKind;
}

/** DayDto: a day's shifts, sales, tips and money, under the same date key as the calendar grid. */
export interface CalendarDayData
  extends Omit<Wire.DayDto, 'shifts' | 'deduction_reason' | 'fine' | 'premium' | 'overtime' | 'salary' | 'version'> {
  shifts: DayShiftEntry[];
  /** The fine alone, as stored. Absent on a day kept from before the server sent it. `deductions` is meals and fines together, for showing. */
  fine?: number;
  /** Why the day cost money, where it was said. */
  deduction_reason?: DeductionReason | null;
  /** The night and holiday premium, already inside earned. Absent on a day kept from before the server sent it. */
  premium?: number;
  /**
   * The day's part of the overtime and its share of the weekly and monthly wage: not inside earned. Over a range,
   * earned + overtime + salary of its days is the range's total_earned (see earnedInRange). Null in a save's answer,
   * which is made without the week around the day.
   */
  overtime?: number | null;
  salary?: number | null;
  /** Bumped by the server on every save; echo it in DaySave.version. */
  version?: number;
  /** This client's own: when the offline save laid over this day was queued. Never from the server, never sent back. */
  queued_at?: number;
}

/** StruckDayDto: a day a stroke across the calendar reached. */
export interface StruckDay extends CalendarDayData, Partial<Pick<Wire.StruckDayDto, 'changed'>> {}

/** The range response: days plus the totals worked out for them. */
/** One rate, and the day the bank actually published it: rate is the national bank's, which every figure is built on; market is what a commercial bank will actually buy the currency for. */
export type RateUsed = Wire.RateUsedDto;

/** A place's money in the base currency; converted is null where its currency had no rate, and its money is not in the totals. */
export type ConvertedPlace = Wire.ConvertedPlaceDto;

/** The range restated in one currency. Unconverted names the currencies the bank had no rate for; paid is what arrived, at the rate of the day each payment landed. */
export type Conversion = Wire.ConversionDto;

/** One month exactly as `/days` answers for it, under the same names: 'YYYY-MM', from the first day counted to the last. */
export type MonthTotals = Wire.MonthTotalDto;

/** A day's money and nothing else, as the days of `/days` over the same run carry it. */
export type DayEarned = Wire.DayEarnedDto;

/** A run of months with each month's totals, and its days in brief: what statistics draws its year from. */
export type MonthlyResponse = Wire.MonthlyDto;

/** The figures the badges are measured against, as the server counts them over all of time. */
export type BadgeFigures = Wire.BadgeFiguresDto;

/** DaysDto: the days of a range plus the totals worked out for them. */
export interface DaysResponse
  extends Omit<Wire.DaysDto, 'days' | 'deductions_by_reason' | 'raises' | 'expenses_by_kind' | 'by_zone' | 'events'> {
  days: CalendarDayData[];
  /** The fines alone, split by what caused them, largest first. */
  deductions_by_reason: DeductionSplit[];
  /** Every time the rate moved on a shift worked in the range, newest first. */
  raises: Raise[];
  /** What the work cost, split by kind. */
  expenses_by_kind: ExpenseSplit[];
  /** Tips and hours by zone, for every zone anybody named. */
  by_zone: ZoneTotal[];
  /** Everything overlapping the range, once each rather than repeated on every day it covers. */
  events: CalendarEvent[];
}

/** Why a day cost money. 'unsaid' is the bucket for fines nobody labelled. */
export type DeductionReason =
  | 'breakage'
  | 'shortfall'
  | 'late'
  | 'waste'
  | 'uniform'
  | 'other';

/** Fines of one kind over a range: how much, and on how many days. */
/** Fines of one kind over a range: how much, and on how many days. */
export interface DeductionSplit extends Omit<Wire.DeductionReasonDto, 'reason'> {
  reason: DeductionReason | 'unsaid';
}

/** One change of rate: when, between what, and what it has come to since. */
/** One change of rate: when, between what, and what it has come to since against work actually done. */
export interface Raise extends Omit<Wire.RaiseDto, 'period'> {
  /** The two rates are always in the same one. */
  period: SalaryPeriod;
}

/** What getting to a place costs, and what it does to the hourly rate. */
/** What getting to a place costs, and what it does to the hourly rate: per_hour_with_travel is what an hour is really worth there. */
export type Commute = Wire.CommuteDto;

/** What the work cost, as opposed to what the venue took off somebody. */
export type ExpenseKind = 'transport' | 'uniform' | 'tools' | 'food' | 'training' | 'other';

export interface ExpenseSplit extends Omit<Wire.ExpenseKindDto, 'kind'> {
  kind: ExpenseKind;
}

/** ExpenseDto: expected is true where nobody has confirmed it yet, rule_id the standing cost it came from. */
export interface Expense extends Omit<Wire.ExpenseDto, 'kind'> {
  kind: ExpenseKind;
}

/** ExpenseCreateDto. */
export interface ExpenseCreate extends Omit<Wire.ExpenseCreateDto, 'kind'> {
  kind: ExpenseKind;
}

/** A cost that comes round: a travel pass, a locker, the whip-round for the staff room. */
/** A cost that comes round: a travel pass, a locker, the whip-round for the staff room. */
export interface ExpenseRule extends Omit<Wire.ExpenseRuleDto, 'kind' | 'period'> {
  kind: ExpenseKind;
  /** day_of_month (1..28) holds for a monthly rhythm, weekday (Monday = 0) for a weekly one. */
  period: 'month' | 'week';
}

export interface ExpenseRuleSave extends Omit<Wire.ExpenseRuleSaveDto, 'kind' | 'period'> {
  kind: ExpenseKind;
  period: 'month' | 'week';
}

/** One line somebody can check against a payslip: what the app worked out, how it got there, and room for what… */
/** One line somebody can check against a payslip: what the app worked out and how it got there. */
export interface PayslipLine extends Omit<Wire.PayslipLineDto, 'kind'> {
  kind: 'base' | 'extras' | 'revenue' | 'tips' | 'tip_out' | 'meals' | 'fines' | 'tax';
}

export interface PayslipCheck extends Omit<Wire.PayslipCheckDto, 'lines' | 'stream'> {
  lines: PayslipLine[];
  /** Which payment it is: the whole period, the wage without the commission, or the commission alone. Absent from an older server. */
  stream?: string;
}

/** A piece of paper without which somebody is not allowed on shift. */
export type DocumentKind = 'medical' | 'sanitary' | 'certificate' | 'licence' | 'permit' | 'other';

/** DocumentDto: days_left is negative once it has run out. */
export interface WorkDocument extends Omit<Wire.DocumentDto, 'kind' | 'state'> {
  kind: DocumentKind;
  state: 'expired' | 'urgent' | 'soon' | 'fine';
}

export interface DocumentSave extends Omit<Wire.DocumentSaveDto, 'kind'> {
  kind: DocumentKind;
}

/** A biography made of shifts. */
/** A biography made of shifts. Months are yyyy-MM; money is null unless it was asked for. */
export type WorkHistoryPlace = Wire.WorkHistoryPlaceDto;

export type WorkHistoryMonth = Wire.WorkHistoryMonthDto;

/** Roles are the shift names worked most, the nearest thing here to a job title; by_month is newest first. */
export type WorkHistory = Wire.WorkHistoryDto;

/** PayoutDto: rate_to_base is fixed when it was recorded, so last August's wage stops changing with the rate. */
export interface Payout extends Omit<Wire.PayoutDto, 'stream' | 'kind'> {
  /** Which of the place's payments this settles: everything, wage or commission. */
  stream: 'all' | 'wage' | 'commission';
  kind: PayoutKind;
}

/** The аванс arrives mid-month and the расчёт closes it. */
export type PayoutKind = 'settlement' | 'advance' | 'bonus' | 'cash';

export interface PayoutCreate
  extends Omit<Wire.PayoutCreateDto, 'period_from' | 'period_to' | 'received_on' | 'stream' | 'kind'> {
  period_from: string;
  period_to: string;
  received_on: string;
  /** Which of the place's payments this settles; 'all' where it pays everything. */
  stream: 'all' | 'wage' | 'commission';
  kind: PayoutKind;
}

/** How long a goal covers. */
export type GoalPeriod = 'day' | 'week' | 'month' | 'year';

/** An amount to aim for. */
/** An amount to aim for, and the stretch it governs right now. */
export interface Goal extends Omit<Wire.GoalItemDto, 'period'> {
  period: GoalPeriod;
}

/** The anchor is any date inside the period being named; null for the standing goal. */
export interface GoalSave extends Omit<Wire.GoalSaveDto, 'period'> {
  period: GoalPeriod;
}

/** One pay period at one place: what is owed, what came, where that leaves it. */
/** One pay period at one place: what is owed, what came, where that leaves it. */
export interface PayPeriodRow extends Omit<Wire.PayPeriodDto, 'status' | 'stream' | 'settled'> {
  /** 'partial' is an advance with the settlement still to come: money is outstanding, but nobody has done anything wrong. */
  status: 'open' | 'due' | 'overdue' | 'partial' | 'paid' | 'short' | 'over';
  stream: 'all' | 'wage' | 'commission';
  /** Set where this shortfall has been closed: 'paid' if the money arrived off the books, 'written-off' if it never will. */
  settled: 'paid' | 'written-off' | null;
}

/** A place that has come up short more than once running. */
/** A place that has come up short more than once running. */
export interface Shortfall extends Omit<Wire.ShortfallDto, 'stream' | 'kind'> {
  stream: 'all' | 'wage' | 'commission';
  /** 'short' where money came and fell short; 'unpaid' where nothing came for the whole run. Absent from an older server. */
  kind?: 'short' | 'unpaid';
}

/** A place owing for periods running that no payment has ever been recorded from: an invitation, not an accusation. */
/** A place owing for periods running that no payment has ever been recorded from: an invitation, not an accusation. */
export interface Unrecorded extends Omit<Wire.UnrecordedDto, 'stream'> {
  stream: 'all' | 'wage' | 'commission';
}

export interface Reconciliation extends Omit<Wire.ReconciliationDto, 'periods' | 'shortfalls' | 'unrecorded'> {
  periods: PayPeriodRow[];
  shortfalls: Shortfall[];
  /** Absent from an older server. */
  unrecorded?: Unrecorded[];
}

/** A day is always sent whole, never patched. */
/** What a shift on a saved day may leave out: absent keeps whatever was there. */
type DayShiftOptional = 'actual_start' | 'actual_end' | 'break_minutes' | 'revenue' | 'guests' | 'auto_closed';

/** A day is always sent whole, never patched. */
export interface DaySave extends Omit<Wire.DaySaveDto, 'shifts' | 'sales' | 'deduction_reason' | 'version'> {
  shifts: (Omit<Wire.DayShiftSaveDto, DayShiftOptional | 'zone'> &
    Partial<Pick<Wire.DayShiftSaveDto, DayShiftOptional>> & {
      /** Where in the venue. Absent leaves whatever was there. */
      zone?: ShiftZone;
    })[];
  sales: Wire.DaySaleSaveDto[];
  deduction_reason?: DeductionReason | null;
  /** The version this client loaded, echoed back so the server can refuse a save over an edit made on another device. */
  version?: number;
}

export const NOTE_MAX_LENGTH = 500;

export const EMPTY_SUMMARY: DaysResponse = {
  days: [],
  hours: 0,
  planned_hours: 0,
  shifts_earned: 0,
  sales_earned: 0,
  tips_earned: 0,
  period_earned: 0,
  total_earned: 0,
  planned_earned: 0,
  days_worked: 0,
  days_planned: 0,
  paid: 0,
  difference: 0,
  tip_out: 0,
  deductions: 0,
  deductions_by_reason: [],
  raises: [],
  expenses_by_kind: [],
  expenses: 0,
  travel_share_of_tips: null,
  tax: 0,
  net_earned: 0,
  holiday_accrued: 0,
  currencies: [],
  conversion: null,
  by_location: [],
  overtime_hours: 0,
  night_hours: 0,
  premium_earned: 0,
  overtime_earned: 0,
  revenue_earned: 0,
  revenue_counted: 0,
  guests_counted: 0,
  average_cheque: null,
  by_zone: [],
  events: [],
};

/** The swatches offered for days and events. */
/** Two rows of hues, then a deep step under each. */
export const MARK_COLOURS: { label: string; value: string }[] = [
  { label: 'Coral', value: '#FF5C7A' },
  { label: 'Amber', value: '#FFA53D' },
  { label: 'Lemon', value: '#F5C518' },
  { label: 'Lime', value: '#5CD65C' },
  { label: 'Emerald', value: '#22C55E' },
  { label: 'Teal', value: '#14B8A6' },
  { label: 'Sky', value: '#38BDF8' },
  { label: 'Indigo', value: '#6366F1' },
  { label: 'Violet', value: '#A855F7' },
  { label: 'Magenta', value: '#EC4899' },
  { label: 'Slate', value: '#64748B' },
  { label: 'Graphite', value: '#334155' },

  { label: 'Rosewood', value: '#B91C4A' },
  { label: 'Rust', value: '#C2620E' },
  { label: 'Ochre', value: '#A16207' },
  { label: 'Moss', value: '#3F7A24' },
  { label: 'Pine', value: '#15803D' },
  { label: 'Deep teal', value: '#0F766E' },
  { label: 'Deep sky', value: '#0369A1' },
  { label: 'Deep indigo', value: '#4338CA' },
  { label: 'Deep violet', value: '#6D28D9' },
  { label: 'Plum', value: '#A21CAF' },
  { label: 'Clay', value: '#8D6E63' },
  { label: 'Ink', value: '#1E293B' },
];

/** A day's own fine. `deductions` has the place's meal money in it, and a client cannot take that back out: echoed, it would be stored as a fine and charged again. */
export const fineOf = (day: CalendarDayData | undefined): number | null => day?.fine ?? day?.deductions ?? null;

/** Turns a stored day back into the payload the save endpoint expects. */
export function toSavePayload(day: CalendarDayData | undefined): DaySave {
  return {
    shifts: (day?.shifts ?? []).map((entry) => ({
      shift_id: entry.shift_id,
      worked: entry.worked,
      needs_cover: entry.needs_cover,
      // The recorded clock survives every unrelated edit of the day.
      actual_start: entry.actual_start,
      actual_end: entry.actual_end,
      break_minutes: entry.break_minutes,
      revenue: entry.revenue,
      // The covers counted and the section worked survive too.
      guests: entry.guests,
      zone: entry.zone,
      auto_closed: entry.auto_closed,
    })),
    sales: (day?.sales ?? []).map((entry) => ({
      sales_id: entry.sales_id,
      quantity: entry.quantity,
    })),
    tips: day?.tips ?? null,
    tips_cash: day?.tips_cash ?? null,
    tip_pool: day?.tip_pool ?? null,
    deductions: fineOf(day),
    deduction_reason: day?.deduction_reason ?? null,
    note: day?.note ?? null,
    colour: day?.colour ?? null,
  };
}

/** "350 / hour + 3%", or just the half that exists. */
/** «180 / час» — ставка словами читателя. */
export function rateLabel(template: ShiftTemplate, t: (key: string) => string = (key) => key): string {
  const amount = template.salary_amount;
  const period = t(`per ${template.salary_period}`);
  // Non-breaking throughout: «180 / час» is one fact, and a sidebar narrow
  // enough to split it leaves a line reading «180 /».
  const base = amount === null ? period : `${amount}\u00A0/\u00A0${t(template.salary_period)}`;

  return template.revenue_percent === null
    ? base
    : amount === null
      ? `${template.revenue_percent}%`
      : `${base} + ${template.revenue_percent}%`;
}

export interface EmojiGroup {
  label: string;
  emojis: string[];
}

/** Grouped by the kind of work rather than thrown together, so picking one is a glance instead of a scan. */
export const EMOJI_GROUPS: EmojiGroup[] = [
  {
    label: 'Time of day',
    emojis: ['☀️', '🌤️', '🌅', '🌆', '🌙', '🌃', '⭐️', '🕐'],
  },
  {
    label: 'Food and drink',
    emojis: ['☕️', '🍺', '🍸', '🍽️', '🍕', '🍔', '🥐', '🧋', '🍳', '🥂'],
  },
  {
    label: 'Retail and service',
    emojis: ['🛍️', '💳', '🧾', '📦', '🏪', '💈', '💇', '🧴', '🪒', '🧺'],
  },
  {
    label: 'Trades and transport',
    emojis: ['🔧', '🔨', '🪚', '🚚', '🚕', '🚜', '🏗️', '⚡️', '🪜', '🧱'],
  },
  {
    label: 'Care and health',
    emojis: ['🏥', '💊', '🩺', '🚑', '🧑‍⚕️', '🦷', '🐕', '👶'],
  },
  {
    label: 'Desk and study',
    emojis: ['💻', '📊', '📞', '🎧', '✏️', '📚', '🖥️', '🗂️'],
  },
  {
    label: 'Facilities',
    emojis: ['🧹', '🧽', '🔑', '🛎️', '🚪', '🪣', '🌿', '🛡️'],
  },
  {
    label: 'Status',
    emojis: ['✅', '❗️', '⏸️', '🏖️', '🤒', '🎓', '✈️', '🏠'],
  },
];

/** Flat list, kept for anything that just needs "is this one of ours". */
export const SHIFT_EMOJIS = EMOJI_GROUPS.flatMap((group) => group.emojis);

/** What to call a place in a sentence. */
export const placeName = (total: { location_id: number; name: string }, unplaced: string): string =>
  total.location_id === 0 ? unplaced : total.name;
