/** Mirrors the contracts in src/Application/Features/business/DTOs. */

export type SalaryPeriod = 'hour' | 'day' | 'week' | 'month';

export const SALARY_PERIODS: { value: SalaryPeriod; label: string }[] = [
  { value: 'hour', label: 'Hour' },
  { value: 'day', label: 'Day' },
  { value: 'week', label: 'Week' },
  { value: 'month', label: 'Month' },
];

/** Where a shift's tips come from. */
export type TipSource = 'personal' | 'pool';

export interface ShiftTemplate {
  id: number;
  name: string;
  symbol: string | null;
  location_id: number | null;
  location_name: string | null;
  location_colour: string | null;
  /** The template's own colour, or null when it borrows the place's. */
  colour: string | null;
  /** What to draw: own colour first, the place's as a fallback. */
  effective_colour: string | null;
  /** "HH:mm". */
  start_time: string;
  end_time: string;
  salary_period: SalaryPeriod;
  salary_amount: number | null;
  /** A share of the shift's takings, paid on top of the rate. Null means none. */
  revenue_percent: number | null;
  tip_source: TipSource;
  /** This person's slice of the pool, where the tips are pooled. */
  tip_pool_percent: number | null;
  /** Unpaid minutes inside the shift. */
  break_minutes: number;
  /** Paid hours, breaks already deducted. */
  hours: number;
  archived: boolean;
  /** Whether a day with this shift paints itself in its colour. */
  paints_day?: boolean;
  /** Weekdays that run other hours than start_time and end_time; empty when none do. */
  week_hours: WeekHours[];
  /** Whether its shifts open and close themselves by the schedule. */
  auto_clock: boolean;
}

/** One weekday's own hours on a template. ISO: Monday is 1, Sunday is 7. */
export interface WeekHours {
  weekday: number;
  /** "HH:mm". */
  start_time: string;
  end_time: string;
}

export interface ShiftCreate {
  name: string;
  symbol: string | null;
  location_id: number | null;
  /** '#RRGGBB', or null to go back to the place's colour. */
  colour: string | null;
  start_time: string;
  end_time: string;
  salary_period: SalaryPeriod;
  salary_amount: number | null;
  revenue_percent: number | null;
  tip_source: TipSource;
  tip_pool_percent: number | null;
  break_minutes: number;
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

export interface WorkLocation {
  id: number;
  name: string;
  address: string | null;
  colour: string;
  pay_period: PayPeriodKind;
  pay_day: number;
  pay_anchor: string;
  current_period_from: string;
  current_period_to: string;
  overtime_weekly_hours: number;
  overtime_multiplier: number;
  /** 1 means the place pays no night premium at all. */
  night_multiplier: number;
  night_from: string;
  night_to: string;
  public_holiday_multiplier: number;
  /** '' means no holiday calendar, so no holiday premium. */
  holiday_country: string;
  /** True: a night hour on a public holiday earns both premiums. False: the
   * holiday rate replaces the night rate there, the rule a place made before
   * the choice existed keeps until its owner switches. Absent from an older
   * server, which counted the old way. */
  premiums_stack?: boolean;
  tip_out_of_tips_percent: number;
  tip_out_of_sales_percent: number;
  meal_deduction: number;
  /** Withheld at source, as a percent. */
  tax_percent: number;
  tax_tips: boolean;
  /** Accrued for later, never part of what was earned now. */
  holiday_percent: number;
  /** Empty means "whatever the app is set to". */
  currency: string;
  archived: boolean;
  /** Empty where the sales commission arrives with everything else. */
  sales_pay_period: PayPeriodKind | '';
  sales_pay_day: number;
  sales_pay_anchor: string;
  latitude: number | null;
  longitude: number | null;
  /** Hours after which an unpaid break applies itself. 0 is off. */
  auto_break_after_hours: number;
  auto_break_minutes: number;
  /** The hourly rate this person will not go under here. 0 is off. */
  minimum_hourly: number;
  /** The journey here, one way, in minutes. Zero means nobody has said. */
  commute_minutes: number;
  /** What one trip costs, one way. */
  commute_cost: number;
  /** The city, as its owner names it. Empty/absent means unsaid. */
  city?: string;
}

export interface WorkLocationCreate {
  name: string;
  address: string | null;
  colour: string;
  pay_period: PayPeriodKind;
  pay_day: number;
  pay_anchor: string | null;
  overtime_weekly_hours: number;
  overtime_multiplier: number;
  night_multiplier: number;
  night_from: string;
  night_to: string;
  public_holiday_multiplier: number;
  holiday_country: string;
  tip_out_of_tips_percent: number;
  tip_out_of_sales_percent: number;
  meal_deduction: number;
  tax_percent: number;
  tax_tips: boolean;
  holiday_percent: number;
  /** Null means "use the app's currency". */
  currency: string | null;
  /** Empty leaves the commission on the main cycle. */
  sales_pay_period: PayPeriodKind | '';
  sales_pay_day: number;
  sales_pay_anchor: string | null;
  latitude?: number | null;
  longitude?: number | null;
  auto_break_after_hours?: number;
  auto_break_minutes?: number;
  minimum_hourly?: number;
  commute_minutes?: number;
  commute_cost?: number;
  /** The city, as its owner names it. Empty/absent means unsaid. */
  city?: string;
  /** Absent keeps what the place has; a new place stacks. */
  premiums_stack?: boolean;
}

export interface LocationTotal {
  location_id: number;
  name: string;
  colour: string;
  hours: number;
  earned: number;
  days_worked: number;
  tips: number;
  sales: number;
  tip_out: number;
  deductions: number;
  /** Everything the place produced per paid hour. */
  per_hour: number;
  /** The same place with the journey counted in. */
  commute: Commute | null;
  tax: number;
  /** earned minus tax. */
  net: number;
  holiday: number;
  currency: string;
}

export interface SalesPosition {
  id: number;
  name: string;
  price: number;
  /** Percent of the price kept per unit, e.g. 7.5. */
  percentage: number | null;
  archived: boolean;
}

export interface SalesCreate {
  name: string;
  price: number;
  percentage: number | null;
}

export interface DaySale {
  sales_id: number;
  name: string;
  quantity: number;
  unit_price: number;
  percentage: number;
  earned: number;
}

/** Where in the venue a shift was worked. */
export type ShiftZone = 'unset' | 'hall' | 'bar' | 'terrace' | 'banquet' | 'takeaway';

export interface ZoneTotal {
  zone: ShiftZone;
  hours: number;
  tips: number;
  /** Tips per paid hour there — the figure the argument is about. */
  tips_per_hour: number;
  shifts: number;
}

export interface DayShiftEntry {
  shift_id: number;
  name: string;
  symbol: string | null;
  colour: string | null;
  start_time: string;
  end_time: string;
  hours: number;
  earned: number;
  /** What the shift took, where it was recorded. Null is "not counted". */
  revenue: number | null;
  /** How many it served. */
  guests: number | null;
  /** Where in the venue. "unset" is an answer: nobody said. */
  zone: ShiftZone;
  /** The agreed share of it, already inside earned. */
  revenue_percent: number | null;
  /** False means planned rather than done. */
  worked: boolean;
  /** Asking the team to take this one. */
  needs_cover: boolean;
  /** "HH:mm" where the recorded clock differs from the plan. Either may stand alone on a planned shift. */
  actual_start: string | null;
  actual_end: string | null;
  /** Unpaid minutes inside the shift as placed on this day. */
  break_minutes: number;
  /** The automatic close has had its say here, whether it closed the shift or was told to leave it alone. */
  auto_closed: boolean;
  /** This client's own: cover asked for here, with the save carrying it not answered yet. Apart from `needs_cover` because a queued save is measured against what the store held, and has to find that it changed. Never from the server, never sent back. */
  cover_asked?: boolean;
}

/** Something that occupies days without being work. */
export type EventKind = 'ordinary' | 'vacation' | 'sick' | 'dayoff';

export interface CalendarEvent {
  id: number;
  name: string;
  symbol: string | null;
  colour: string;
  /** 'YYYY-MM-DD'. */
  start_date: string;
  /** Inclusive, and equal to start_date for a single day. */
  end_date: string;
  /** "HH:mm", or null when it lasts all day. */
  start_time: string | null;
  end_time: string | null;
  note: string | null;
  /** Leave and sickness leave the pace alone; ordinary events never touched it. */
  kind: EventKind;
  /** How many days it covers, both ends included. */
  days: number;
  /** Monday-first weekday numbers, comma-joined; null = a one-off. */
  repeat_weekdays: string | null;
  repeat_until: string | null;
  /** What it cost, per occurrence. Never inside anything earned. */
  cost: number;
  /** The palette entry it came from, for grouping a year's lessons. */
  template_id: number | null;
}

/** A palette entry for the calendar's non-working side: «английский», «вождение», the gym. */
export interface EventTemplate {
  id: number;
  name: string;
  symbol: string | null;
  colour: string;
  kind: EventKind;
  start_time: string | null;
  end_time: string | null;
  /** Null is "not counted", which is not the same as zero. */
  cost: number | null;
  archived: boolean;
  hours: number;
}

export interface EventTemplateSave {
  name: string;
  symbol: string | null;
  colour: string;
  kind: EventKind;
  start_time: string | null;
  end_time: string | null;
  cost: number | null;
}

export interface EventSave {
  name: string;
  symbol: string | null;
  colour: string;
  start_date: string;
  end_date: string;
  start_time: string | null;
  end_time: string | null;
  note: string | null;
  repeat_weekdays?: string | null;
  repeat_until?: string | null;
  kind: EventKind;
  cost?: number;
  template_id?: number | null;
}

export interface CalendarDayData {
  /** 'YYYY-MM-DD', the same shape as the calendar grid keys. */
  date: string;
  shifts: DayShiftEntry[];
  sales: DaySale[];
  tips: number | null;
  tips_cash: number | null;
  /** What the room took before the split, where the tips are pooled. */
  tip_pool: number | null;
  /** Handed to support staff; already deducted from earned. */
  tip_out: number;
  /** Meal withholding plus fines; already deducted from earned. For showing: what a save echoes is `fine`. */
  deductions: number;
  /** The fine alone, as stored. Absent on a day kept from before the server sent it. */
  fine?: number;
  /** Why the day cost money, where it was said. */
  deduction_reason?: DeductionReason | null;
  note: string | null;
  /** Set by hand, as '#RRGGBB'. Null means the cell colours itself. */
  colour: string | null;
  /** A worked shift on this day paid less per hour than its place's floor. */
  below_floor: boolean;
  /** Paid hours of the shifts marked worked. */
  hours: number;
  /** The day's own money: its shifts with their night and holiday premium, sales and tips, less tip-out and deductions. */
  earned: number;
  /** Shifts still planned, with the premium they will add. */
  planned: number;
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

/** The range response: days plus the totals worked out for them. */
/** One rate, and the day the bank actually published it. */
export interface RateUsed {
  code: string;
  /** The national bank's published rate — what every figure above is built on. */
  rate: string;
  on: string;
  /** What a commercial bank will actually buy this currency for. */
  market: string | null;
  market_on: string | null;
}

export interface ConvertedPlace {
  location_id: number;
  name: string;
  currency: string;
  earned: number;
  /** Null where this currency had no rate; its money is not in the totals. */
  converted: number | null;
}

export interface Conversion {
  base_currency: string;
  total_earned: number;
  net_earned: number;
  by_location: ConvertedPlace[];
  rates: RateUsed[];
  /** Currencies the bank had no rate for, named rather than counted as one-to-one. */
  unconverted: string[];
  /** What actually arrived, converted at the rate of the day each payment landed rather than at today's. */
  paid: number | null;
}

/** One month exactly as `/days` answers for it, under the same names. */
export interface MonthTotals {
  /** 'YYYY-MM'. */
  month: string;
  /** The first day counted: the first of the month, or where the run begins. */
  from: string;
  /** The last day counted. */
  to: string;
  hours: number;
  planned_hours: number;
  shifts_earned: number;
  sales_earned: number;
  tips_earned: number;
  period_earned: number;
  overtime_earned: number;
  premium_earned: number;
  total_earned: number;
  planned_earned: number;
  days_worked: number;
}

/** A day's money and nothing else, as the days of `/days` over the same run carry it. */
export interface DayEarned {
  date: string;
  earned: number;
  overtime: number;
  salary: number;
}

/** A run of months with each month's totals, and its days in brief: what statistics draws its year from. */
export interface MonthlyResponse {
  months: MonthTotals[];
  days: DayEarned[];
}

/** The figures the badges are measured against, as the server counts them over all of time. */
export interface BadgeFigures {
  shifts: number;
  earned: number;
  tips: number;
  sales_units: number;
  longest_streak: number;
  longest_day: number;
  heaviest_month: number;
  night_shifts: number;
  early_shifts: number;
  weekdays_covered: number;
  fullest_week: number;
}

export interface DaysResponse {
  days: CalendarDayData[];
  hours: number;
  planned_hours: number;
  shifts_earned: number;
  sales_earned: number;
  tips_earned: number;
  /** Weekly and monthly wages, counted once per period they cover. */
  period_earned: number;
  total_earned: number;
  planned_earned: number;
  days_worked: number;
  days_planned: number;
  /** Payouts whose period ends inside the range. */
  paid: number;
  /** paid minus net_earned (the take-home, after tax): negative means short. */
  difference: number;
  /** Handed to support staff; already deducted from total_earned. */
  tip_out: number;
  /** Meals withheld plus fines across the range. */
  deductions: number;
  /** The fines alone, split by what caused them, largest first. */
  deductions_by_reason: DeductionSplit[];
  /** Every time the rate moved on a shift worked in the range, newest first. */
  raises: Raise[];
  /** What the work cost, split by kind. */
  expenses_by_kind: ExpenseSplit[];
  /** Everything the work cost across the range. */
  expenses: number;
  /** What share of the tips the travelling ate, as a percentage. */
  travel_share_of_tips: number | null;
  tax: number;
  /** total_earned minus tax. */
  net_earned: number;
  /** Owed later; deliberately outside every other total. */
  holiday_accrued: number;
  /** More than one entry means the totals mix currencies. */
  currencies: string[];
  /** The range restated in one currency. */
  conversion: Conversion | null;
  by_location: LocationTotal[];
  overtime_hours: number;
  overtime_earned: number;
  /** Hours inside a place's night window, premium places only. */
  night_hours: number;
  /** What night and public-holiday rules added on top of the base. */
  premium_earned: number;
  /** The share of the takings across the range, already inside shifts_earned. */
  revenue_earned: number;
  /** What those shifts took, where it was recorded. */
  revenue_counted: number;
  /** How many people were served, across the shifts that counted. */
  guests_counted: number;
  /** Takings over guests, across the shifts that recorded both. */
  average_cheque: number | null;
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
export interface DeductionSplit {
  reason: DeductionReason | 'unsaid';
  amount: number;
  days: number;
}

/** One change of rate: when, between what, and what it has come to since. */
export interface Raise {
  shift_id: number;
  shift_name: string;
  location_name: string | null;
  on: string;
  before: number;
  after: number;
  /** hour, day, week or month — the two rates are always in the same one. */
  period: 'hour' | 'day' | 'week' | 'month';
  /** What the change has come to since, against work actually done. */
  worth_since: number;
  days_ago: number;
}

/** What getting to a place costs, and what it does to the hourly rate. */
export interface Commute {
  /** One way, in minutes. */
  minutes: number;
  /** One trip, one way. */
  cost: number;
  travel_hours: number;
  fares: number;
  hours_with_travel: number;
  net_after_fares: number;
  /** The number this is all for: what an hour is really worth here. */
  per_hour_with_travel: number;
}

/** What the work cost, as opposed to what the venue took off somebody. */
export type ExpenseKind = 'transport' | 'uniform' | 'tools' | 'food' | 'training' | 'other';

export interface ExpenseSplit {
  kind: ExpenseKind;
  amount: number;
  count: number;
}

export interface Expense {
  id: number;
  date: string;
  amount: number;
  kind: ExpenseKind;
  note: string | null;
  /** Null where it belongs to the trade rather than to an employer. */
  location_id: number | null;
  location_name: string | null;
  /** True where nobody has confirmed it: a standing cost says it happens, and the day has not come or has not been… */
  expected: boolean;
  /** The standing cost it came from, where it came from one. */
  rule_id: number | null;
}

/** A cost that comes round: a travel pass, a locker, the whip-round for the staff room. */
export interface ExpenseRule {
  id: number;
  amount: number;
  kind: ExpenseKind;
  note: string;
  /** "month" or "week". */
  period: 'month' | 'week';
  /** 1..28 for a monthly rhythm. */
  day_of_month: number;
  /** Monday = 0, for a weekly one. */
  weekday: number;
  starts_on: string;
  ends_on: string | null;
  location_id: number | null;
  location_name: string | null;
  /** Occurrences called off, so a screen can offer to put one back. */
  skipped: string[];
  /** When it next falls due, or null once it has ended. */
  next: string | null;
  /** What it comes to in a month, whatever its rhythm. */
  monthly: number;
}

export interface ExpenseRuleSave {
  amount: number;
  kind: ExpenseKind;
  note: string;
  period: 'month' | 'week';
  day_of_month: number;
  weekday: number;
  starts_on: string;
  ends_on: string | null;
  location_id: number | null;
}

/** One line somebody can check against a payslip: what the app worked out, how it got there, and room for what… */
export interface PayslipLine {
  kind: 'base' | 'extras' | 'revenue' | 'tips' | 'tip_out' | 'meals' | 'fines' | 'tax';
  amount: number;
  formula: string;
  hours: number;
  /** True where the line is taken off rather than added. */
  deducted: boolean;
}

export interface PayslipCheck {
  location_id: number;
  location_name: string;
  currency: string;
  period_from: string;
  period_to: string;
  hours: number;
  days_worked: number;
  lines: PayslipLine[];
  gross: number;
  net: number;
  holiday_accrued: number;
  /** Which payment it is: the whole period, the wage without the commission, or the commission alone. Absent from an older server. */
  stream?: string;
}

/** A piece of paper without which somebody is not allowed on shift. */
export type DocumentKind = 'medical' | 'sanitary' | 'certificate' | 'licence' | 'permit' | 'other';

export interface WorkDocument {
  id: number;
  kind: DocumentKind;
  name: string;
  expires_on: string;
  note: string | null;
  /** Negative once it has run out. */
  days_left: number;
  state: 'expired' | 'urgent' | 'soon' | 'fine';
}

export interface DocumentSave {
  kind: DocumentKind;
  name: string;
  expires_on: string;
  note: string | null;
}

/** A biography made of shifts. */
export interface WorkHistoryPlace {
  name: string;
  /** yyyy-MM. */
  from: string;
  to: string;
  shifts: number;
  hours: number;
  /** Null unless money was asked for. */
  per_hour: number | null;
  currency: string;
}

export interface WorkHistoryMonth {
  /** yyyy-MM. */
  month: string;
  /** Календарных дней, в которые была хотя бы одна отработанная смена. */
  days: number;
  shifts: number;
  hours: number;
  /** Null, пока деньги не показаны. */
  earned: number | null;
  per_hour: number | null;
}

export interface WorkHistory {
  shifts: number;
  hours: number;
  /** Months from the first recorded shift to the last, both ends counted. */
  months: number;
  first_month: string | null;
  last_month: string | null;
  places: WorkHistoryPlace[];
  /** The shift names worked most — the nearest thing here to a job title. */
  roles: string[];
  /** Помесячно, свежие сверху — то, что спрашивает бухгалтер. */
  by_month: WorkHistoryMonth[];
}

export interface Payout {
  id: number;
  period_from: string;
  period_to: string;
  amount: number;
  received_on: string;
  note: string | null;
  /** Null when the payment was not attributed to a place. */
  location_id: number | null;
  location_name: string | null;
  /** Which of the place's payments this settles: everything, wage or commission. */
  stream: 'all' | 'wage' | 'commission';
  /** What kind of payment it is; see PayoutKind. */
  kind: PayoutKind;
  /** The currency it arrived in. Empty is the app's own. */
  currency: string;
  /** Hryvnia per unit on the day it arrived, fixed when it was recorded — so last August's wage stops changing… */
  rate_to_base: number | null;
  /** The day that rate was published for. Weekends look back. */
  rate_on: string | null;
}

/** The аванс arrives mid-month and the расчёт closes it. */
export type PayoutKind = 'settlement' | 'advance' | 'bonus' | 'cash';

export interface PayoutCreate {
  period_from: string;
  period_to: string;
  amount: number;
  received_on: string;
  note: string | null;
  location_id: number | null;
  /** Which of the place's payments this settles; 'all' where it pays everything. */
  stream: 'all' | 'wage' | 'commission';
  kind: PayoutKind;
}

/** How long a goal covers. */
export type GoalPeriod = 'day' | 'week' | 'month' | 'year';

/** An amount to aim for. */
export interface Goal {
  id: number;
  period: GoalPeriod;
  amount: number;
  anchor: string | null;
  note: string | null;
  /** The stretch this goal governs right now. */
  current_from: string;
  current_to: string;
}

export interface GoalSave {
  period: GoalPeriod;
  amount: number;
  /** Any date inside the period being named; null for the standing goal. */
  anchor: string | null;
  note: string | null;
}

/** One pay period at one place: what is owed, what came, where that leaves it. */
export interface PayPeriodRow {
  location_id: number;
  location_name: string;
  colour: string;
  period_from: string;
  period_to: string;
  /** When the money is due, from the place's own pay day. */
  due_on: string;
  /** Take-home for the period: earned less tax withheld. */
  expected: number;
  paid: number;
  /** paid minus expected; negative is a shortfall. */
  difference: number;
  hours: number;
  /** 'partial' is an advance with the settlement still to come: money is outstanding, but nobody has done anything… */
  status: 'open' | 'due' | 'overdue' | 'partial' | 'paid' | 'short' | 'over';
  days_late: number;
  /** Which payment this row is. */
  stream: 'all' | 'wage' | 'commission';
  /** Set where this shortfall has been closed: 'paid' if the money arrived off the books, 'written-off' if it… */
  settled: 'paid' | 'written-off' | null;
  settled_note: string | null;
  /** How much of what arrived was an advance. */
  paid_advance: number;
}

/** A place that has come up short more than once running. */
export interface Shortfall {
  location_id: number;
  location_name: string;
  periods: number;
  /** How much is missing, as a positive amount. */
  total_short: number;
  since: string;
  /** Which payment is short, where a place settles more than one. */
  stream: 'all' | 'wage' | 'commission';
  /** 'short' where money came and fell short; 'unpaid' where nothing came for the whole run. Absent from an older server. */
  kind?: 'short' | 'unpaid';
}

/** A place owing for periods running that no payment has ever been recorded from: an invitation, not an accusation. */
export interface Unrecorded {
  location_id: number;
  location_name: string;
  periods: number;
  since: string;
  stream: 'all' | 'wage' | 'commission';
}

export interface Reconciliation {
  periods: PayPeriodRow[];
  shortfalls: Shortfall[];
  /** Everything still owed across every place. */
  awaited: number;
  /** Owed and past its due date. */
  overdue: number;
  /** Absent from an older server. */
  unrecorded?: Unrecorded[];
}

/** A day is always sent whole, never patched. */
export interface DaySave {
  shifts: {
    shift_id: number;
    worked: boolean;
    needs_cover: boolean;
    actual_start?: string | null;
    actual_end?: string | null;
    break_minutes?: number | null;
    /** What this shift took. Null leaves it uncounted, not zero. */
    revenue?: number | null;
    /** How many it served. Null leaves it uncounted, not zero. */
    guests?: number | null;
    /** Where in the venue. Absent leaves whatever was there. */
    zone?: ShiftZone;
    /** What this client last saw of the automatic close, echoed so a save that never knew cannot undo it. */
    auto_closed?: boolean;
  }[];
  tips_cash: number | null;
  deductions: number | null;
  deduction_reason?: DeductionReason | null;
  sales: { sales_id: number; quantity: number }[];
  tips: number | null;
  /** The day's pool before the split; the server works out the share. */
  tip_pool: number | null;
  note: string | null;
  /** '#RRGGBB', or null to clear it. */
  colour: string | null;
  /** The version this client loaded, echoed back so the server can refuse a save over an edit made on another… */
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
