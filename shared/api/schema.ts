// Generated from openapi.json by scripts/openapi.sh. Do not edit: change the
// server and run the script. Each type is a schema of the document, written
// as the server writes it: every property present, null where it may be.

export type AcceptAssignmentDto = {
  template_id: number;
};

export type AcceptedCoverDto = {
  date: string;
  shift_name: string;
  start_time: string;
  end_time: string;
  taken_by: string;
};

export type AccountSession = {
  id: number;
  created_at: string;
  expires_at: string;
  user_agent: string | null;
};

export type AdvertDto = {
  text: string | null;
};

export type AdvertReadDto = {
  pay_amount: number | null;
  pay_period: string | null;
  percent: number | null;
  start: string | null;
  end: string | null;
  break_minutes: number | null;
};

export type AppleAppLinkDetailDto = {
  appIDs: string[];
  components: Record<string, string>[];
};

export type AppleAppLinksDto = {
  details: AppleAppLinkDetailDto[];
};

export type AppleAppSiteAssociationDto = {
  applinks: AppleAppLinksDto;
};

export type AskDto = {
  text: string | null;
  from: string | null;
  to: string | null;
  today: string | null;
  money: MoneyQuery | null;
  lang: string | null;
};

export type AssetLinkDto = {
  relation: string[];
  target: AssetLinkTargetDto;
};

export type AssetLinkTargetDto = {
  namespace: string;
  package_name: string;
  sha256_cert_fingerprints: string[];
};

export type AssignmentDto = {
  id: number;
  user_id: number;
  user_name: string;
  date: string;
  title: string;
  start: string;
  end: string;
  note: string | null;
  status: string;
  role: string;
};

export type AssignmentSaveDto = {
  user_id: number;
  date: string;
  title: string;
  start: string;
  end: string;
  note: string | null;
  role: string | null;
};

export type AssistantMessageDto = {
  id: number;
  role: string;
  text: string;
  source: string | null;
  created_at: string;
};

export type AssistantReportDto = {
  title: string;
  from: string;
  to: string;
  summary: string;
  paragraphs: string[];
  stats: AssistantStatDto[];
  source: string;
};

export type AssistantStatDto = {
  label: string;
  value: string;
  hint: string | null;
};

export type AuthResponseDto = {
  access_token: string;
  refresh_token: string;
  expires_at: string;
};

export type AvailabilityDto = {
  user_id: number;
  date: string;
  reason: string | null;
  mine: boolean;
};

export type AvailabilitySaveDto = {
  date: string | null;
  reason: string | null;
};

export type AvatarDto = {
  kind: string | null;
  data: string | null;
};

export type BackupCodesDto = {
  backup_codes: string[];
};

export type BadgeFiguresDto = {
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
};

export type BriefBlockDto = {
  kind: string;
  emoji: string;
  title: string;
  lines: BriefLineDto[];
};

export type BriefFacts = {
  date: string;
  weekday: string;
  shiftName: string | null;
  shiftFrom: string | null;
  shiftTo: string | null;
  monthEarned: number;
  monthShifts: number;
  monthHours: number;
  goal: number | null;
  goalProgress: number | null;
  projectedMonth: number;
  streakDays: number;
  bestDayAmount: number;
  bestDayDate: string | null;
  tipsShare: number;
  daysToPayday: number | null;
  paydayAmounts: CurrencyAmount[] | null;
  highlights: string[];
  monthByCurrency: CurrencyAmount[] | null;
  plannedCurrencies: string[] | null;
};

export type BriefLineDto = {
  text: string;
  value: string | null;
  tone: string | null;
};

export type BriefPageDto = {
  blocks: BriefBlockDto[];
  facts: BriefFacts;
};

export type BriefTodayDto = {
  date: string;
  headline: string;
  body: string;
  tip: string | null;
  mood: string | null;
  source: string;
  written_at: string;
  model_wording: boolean;
};

export type BulkColourDto = {
  days: DayColourDto[];
};

export type BulkShiftDto = {
  dates: string[];
  shift_id: number;
  mode: string;
};

export type CardSettingsDto = {
  on: boolean;
  show_places: boolean;
  show_money: boolean;
  slug: string | null;
};

export type ChangePasswordBody = {
  current_password: string | null;
  new_password: string;
};

export type ChronicleChapterDto = {
  location_id: number;
  name: string;
  first_day: string | null;
  last_day: string | null;
  days: number;
  hours: number;
  earned: number;
  rate_first: number | null;
  rate_last: number | null;
  current: boolean;
  note: string | null;
  currency: string;
};

export type CityMarketDto = {
  median: number;
  low: number;
  high: number;
  employers: number;
  listings: number;
};

export type CityPayDto = {
  city: string;
  hours: number;
  days: number;
  per_hour: number;
  market: CityMarketDto | null;
};

export type ClientErrorDto = {
  message: string | null;
  path: string | null;
  build: string | null;
};

export type ClientPlatformDto = {
  min_supported: string | null;
  latest: string | null;
  store_url: string | null;
};

export type ClientPolicyDto = {
  ios: ClientPlatformDto;
  android: ClientPlatformDto;
};

export type CodeBody = {
  code: string;
};

export type CommuteDto = {
  minutes: number;
  cost: number;
  travel_hours: number;
  fares: number;
  hours_with_travel: number;
  net_after_fares: number;
  per_hour_with_travel: number;
};

export type ConsentsBody = {
  model_wording: boolean | null;
  photo_reading: boolean | null;
};

export type ConsentsDto = {
  model_wording: boolean;
  photo_reading: boolean;
  model_available: boolean;
  photo_available: boolean;
};

export type ContactsDto = {
  phone: string | null;
  telegram: string | null;
};

export type ContractDto = {
  text: string | null;
};

export type ContractQuestionsDto = {
  read: boolean;
  missing: string[];
  also: string[];
};

export type ConversionDto = {
  base_currency: string;
  total_earned: number;
  net_earned: number;
  by_location: ConvertedPlaceDto[];
  rates: RateUsedDto[];
  unconverted: string[];
  paid: number | null;
};

export type ConvertedPlaceDto = {
  location_id: number;
  name: string;
  currency: string;
  earned: number;
  converted: number | null;
};

export type CopyWeekResultDto = {
  copied: number;
};

export type CoverageDayDto = {
  date: string;
  roles: CoverageRoleDto[];
  unset: number;
};

export type CoverageRoleDto = {
  role: string;
  count: number;
};

export type CreateTeamBody = {
  name: string;
};

export type CsvPreviewDto = {
  header: string[];
  mapping: Record<string, number>;
  total: number;
  problems: string[];
  taken: string[];
  order: string;
  ambiguous: boolean;
  rows: CsvPreviewRowDto[];
};

export type CsvPreviewRowDto = {
  date: string;
  day: string | null;
  hours: string;
  earned: string;
  tips: string;
  place: string;
  currency: string;
  note: string;
  taken: boolean;
  problem: string | null;
};

export type CsvWrittenDto = {
  days: number;
  skipped: number;
  places: number;
};

export type CurrencyAmount = {
  currency: string;
  amount: number;
};

export type DayColourDto = {
  date: string;
  colour: string | null;
};

export type DayDto = {
  date: string;
  shifts: DayShiftDto[];
  sales: DaySaleDto[];
  tips: number | null;
  tips_cash: number | null;
  tip_pool: number | null;
  tip_out: number;
  deductions: number;
  deduction_reason: string | null;
  note: string | null;
  colour: string | null;
  below_floor: boolean;
  hours: number;
  earned: number;
  planned: number;
  version: number;
  fine: number;
  premium: number;
  overtime: number | null;
  salary: number | null;
};

export type DayEarnedDto = {
  date: string;
  earned: number;
  overtime: number;
  salary: number;
};

export type DayHistoryDto = {
  entries: DayHistoryEntryDto[];
};

export type DayHistoryEntryDto = {
  at: string;
  source: string;
  shift_count: number;
  worked_count: number;
  hours: number;
  earned: number;
  tips: number;
  sales_units: number;
};

export type DaySaleDto = {
  sales_id: number;
  name: string;
  quantity: number;
  unit_price: number;
  percentage: number;
  earned: number;
};

export type DaySaleSaveDto = {
  sales_id: number;
  quantity: number;
};

export type DaySaveDto = {
  shifts: DayShiftSaveDto[] | null;
  sales: DaySaleSaveDto[] | null;
  tips: number | null;
  tips_cash: number | null;
  deductions: number | null;
  deduction_reason: string | null;
  note: string | null;
  colour: string | null;
  tip_pool: number | null;
  version: number | null;
};

export type DayShiftDto = {
  shift_id: number;
  name: string;
  symbol: string | null;
  colour: string | null;
  start_time: string;
  end_time: string;
  hours: number;
  earned: number;
  revenue: number | null;
  guests: number | null;
  zone: string;
  revenue_percent: number | null;
  worked: boolean;
  needs_cover: boolean;
  actual_start: string | null;
  actual_end: string | null;
  break_minutes: number;
  auto_closed: boolean;
};

export type DayShiftSaveDto = {
  shift_id: number;
  worked: boolean;
  needs_cover: boolean;
  actual_start: string | null;
  actual_end: string | null;
  break_minutes: number | null;
  revenue: number | null;
  guests: number | null;
  zone: string | null;
  auto_closed: boolean;
};

export type DaysDto = {
  days: DayDto[];
  hours: number;
  planned_hours: number;
  shifts_earned: number;
  sales_earned: number;
  tips_earned: number;
  period_earned: number;
  total_earned: number;
  planned_earned: number;
  days_worked: number;
  days_planned: number;
  paid: number;
  difference: number;
  tip_out: number;
  deductions: number;
  deductions_by_reason: DeductionReasonDto[];
  raises: RaiseDto[];
  expenses_by_kind: ExpenseKindDto[];
  expenses: number;
  travel_share_of_tips: number | null;
  tax: number;
  net_earned: number;
  holiday_accrued: number;
  currencies: string[];
  by_location: LocationTotalDto[];
  overtime_hours: number;
  overtime_earned: number;
  night_hours: number;
  premium_earned: number;
  revenue_earned: number;
  revenue_counted: number;
  guests_counted: number;
  average_cheque: number | null;
  by_zone: ZoneTotalDto[];
  events: EventDto[];
  conversion: ConversionDto | null;
};

export type DeductionReasonDto = {
  reason: string;
  amount: number;
  days: number;
};

export type DeleteAccountBody = {
  password: string | null;
  confirm_login: string;
};

export type DeliveryDto = {
  id: number;
  received_at: string;
  status: string;
  external_id: string | null;
  applied_date: string | null;
  error: string | null;
  payload: string;
};

export type DevResetTokenDto = {
  dev_token: string;
};

export type DeviceSettingsDto = {
  time_zone: string;
  notify_at: string;
  notify_tomorrow: boolean;
  notify_payday: boolean;
  notify_unclosed: boolean;
};

export type DeviceTokenDto = {
  token: string | null;
  platform: string | null;
  language: string | null;
  time_zone: string | null;
  notify_at: string | null;
  notify_tomorrow: boolean | null;
  notify_payday: boolean | null;
  notify_unclosed: boolean | null;
  install_secret: string | null;
};

export type DocumentDto = {
  id: number;
  kind: string;
  name: string;
  expires_on: string;
  note: string | null;
  days_left: number;
  state: string;
};

export type DocumentSaveDto = {
  kind: string | null;
  name: string;
  expires_on: string;
  note: string | null;
};

export type DraftDto = {
  shift_id: number;
  dates: string[];
};

export type DraftPriceDto = {
  base_pay: number;
  hours: number;
  overtime_extra: number;
  overtime_hours: number;
  total: number;
};

export type EmailDto = {
  email: string | null;
};

export type EventDto = {
  id: number;
  name: string;
  symbol: string | null;
  colour: string;
  start_date: string;
  end_date: string;
  start_time: string | null;
  end_time: string | null;
  note: string | null;
  kind: string;
  days: number;
  repeat_weekdays: string | null;
  repeat_until: string | null;
  cost: number;
  template_id: number | null;
};

export type EventSaveDto = {
  name: string;
  symbol: string | null;
  colour: string;
  start_date: string;
  end_date: string;
  start_time: string | null;
  end_time: string | null;
  note: string | null;
  kind: string | null;
  repeat_weekdays: string | null;
  repeat_until: string | null;
  cost: number;
  template_id: number | null;
  client_id: string | null;
};

export type EventTemplateDto = {
  id: number;
  name: string;
  symbol: string | null;
  colour: string;
  kind: string;
  start_time: string | null;
  end_time: string | null;
  cost: number | null;
  archived: boolean;
  hours: number;
};

export type EventTemplateSaveDto = {
  name: string;
  symbol: string | null;
  colour: string;
  kind: string | null;
  start_time: string | null;
  end_time: string | null;
  cost: number | null;
};

export type ExpenseCreateDto = {
  date: string;
  amount: number;
  kind: string | null;
  note: string | null;
  location_id: number | null;
};

export type ExpenseDto = {
  id: number;
  date: string;
  amount: number;
  kind: string;
  note: string | null;
  location_id: number | null;
  location_name: string | null;
  expected: boolean;
  rule_id: number | null;
};

export type ExpenseKindDto = {
  kind: string;
  amount: number;
  count: number;
};

export type ExpenseRuleDto = {
  id: number;
  amount: number;
  kind: string;
  note: string;
  period: string;
  day_of_month: number;
  weekday: number;
  starts_on: string;
  ends_on: string | null;
  location_id: number | null;
  location_name: string | null;
  skipped: string[];
  next: string | null;
  monthly: number;
};

export type ExpenseRuleSaveDto = {
  amount: number;
  kind: string | null;
  note: string;
  period: string | null;
  day_of_month: number;
  weekday: number;
  starts_on: string;
  ends_on: string | null;
  location_id: number | null;
};

export type FatigueDto = {
  fresh_days: number;
  deep_days: number;
  fresh_per_hour: number;
  deep_per_hour: number;
  percent: number;
  noticeable: boolean;
};

export type FeedTokenDto = {
  token: string | null;
};

export type FillResultDto = {
  placed: AssignmentDto[];
  wanted: number;
  shortfall: string | null;
};

export type FillSlotDto = {
  date: string;
  title: string;
  start: string;
  end: string;
  role: string | null;
  count: number;
};

export type ForgetDeviceDto = {
  token: string | null;
};

export type ForgotAnswerDto = Record<string, never>;

export type ForgotBody = {
  email: string | null;
};

export type Gap = {
  id: string;
  kind: string;
  question: string;
  date: string;
  shift_id: number | null;
  shift_name: string | null;
  suggestion: number | null;
};

export type GapAnswerDto = {
  kind: string;
  date: string;
  shift_id: number | null;
  value: number;
};

export type GigAcceptDto = {
  phone: string | null;
  telegram: string | null;
};

export type GigBlockDto = {
  id: number;
  label: string;
  created_at: string;
};

export type GigBlockSaveDto = {
  kind: string | null;
  id: number | null;
  slug: string | null;
};

export type GigDto = {
  id: number;
  venue: string;
  category: string;
  employment: string;
  photos: string[];
  schedule: string | null;
  title: string;
  details: string | null;
  date: string;
  start: string;
  end: string;
  pay_amount: number;
  pay_period: string;
  pay_percent: number | null;
  city: string;
  slots: number;
  status: string;
  created_at: string;
  employer_rating: number | null;
  employer_count: number;
  responses: number;
  is_mine: boolean;
  my_response: GigMyResponseDto | null;
  share_slug: string | null;
  worth: GigWorthDto | null;
  urgent: boolean;
  worked_here: number;
  my_rating: number | null;
  trusted: boolean;
  contact_seen_at: string | null;
  contact_seen_last: string | null;
  contact_seen_count: number;
  hidden: boolean;
};

export type GigMyResponseDto = {
  id: number;
  accepted: boolean;
  stage: string;
  venue_phone: string | null;
  venue_telegram: string | null;
};

export type GigReportAnswerDto = {
  id: number;
  blocked: boolean;
};

export type GigReportRowDto = {
  id: number;
  kind: string;
  target_id: number;
  target_user_id: number;
  reason: string;
  text: string | null;
  reporter_user_id: number;
  reporter_established: boolean;
  created_at: string;
  resolved_at: string | null;
  target: GigReportTargetDto | null;
  open_on_target: number;
};

export type GigReportSaveDto = {
  kind: string | null;
  id: number | null;
  slug: string | null;
  reason: string | null;
  text: string | null;
  block: boolean;
};

export type GigReportTargetDto = {
  title: string | null;
  venue: string | null;
  city: string | null;
  text: string | null;
  slug: string | null;
  hidden: boolean;
  owner_banned: boolean;
};

export type GigRespondDto = {
  message: string | null;
  phone: string | null;
  telegram: string | null;
  quiet: boolean;
};

export type GigResponseDto = {
  id: number;
  user_id: number;
  name: string;
  avatar_kind: string | null;
  avatar_data: string | null;
  message: string | null;
  phone: string | null;
  telegram: string | null;
  accepted: boolean;
  worker_rating: number | null;
  worker_count: number;
  created_at: string;
  stage: string;
};

export type GigSaveDto = {
  venue: string | null;
  category: string | null;
  employment: string | null;
  photos: string[] | null;
  schedule: string | null;
  title: string | null;
  details: string | null;
  date: string | null;
  start: string | null;
  end: string | null;
  pay_amount: number;
  pay_period: string | null;
  pay_percent: number | null;
  city: string | null;
  slots: number;
  urgent: boolean;
};

export type GigStatusDto = {
  status: string | null;
};

export type GigWithResponsesDto = {
  gig: GigDto;
  replies: GigResponseDto[];
};

export type GigWorthDto = {
  offered_per_hour: number;
  your_per_hour: number;
  difference_percent: number;
};

export type GoalCheerDto = {
  period: string;
  period_from: string;
  amount: number;
  celebrated_at: string;
};

export type GoalDto = {
  monthly_goal: number | null;
};

export type GoalHistoryDto = {
  weekly_streak: number;
  cheers: GoalCheerDto[];
};

export type GoalItemDto = {
  id: number;
  period: string;
  amount: number;
  anchor: string | null;
  note: string | null;
  current_from: string;
  current_to: string;
};

export type GoalSaveDto = {
  period: string;
  amount: number;
  anchor: string | null;
  note: string | null;
};

export type GoogleConfigDto = {
  client_id: string | null;
  ios_client_id: string | null;
  android_client_id: string | null;
};

export type GoogleSignInDto = {
  credential: string;
  first_name: string | null;
  last_name: string | null;
};

export type HandoverDto = {
  date: string;
  text: string;
  by: string | null;
  updated_at: string | null;
};

export type HandoverReadDto = {
  note: HandoverDto;
  stops: StopItemDto[];
};

export type HandoverSaveDto = {
  date: string | null;
  text: string | null;
};

export type HookAnswerDto = {
  status: string;
  date: string | null;
};

export type IngestLineDto = {
  sales_id: number;
  name: string;
  quantity: number;
  unit_price: number;
  earned: number;
};

export type IngestPreviewDto = {
  sales: IngestLineDto[];
  tips: number | null;
  tips_cash: number | null;
  deductions: number | null;
  note: string | null;
  replace: boolean;
  shift: IngestShiftDto | null;
};

export type IngestResultDto = {
  status: string;
  date: string | null;
  preview: IngestPreviewDto | null;
};

export type IngestShiftDto = {
  shift_id: number;
  name: string;
  start_time: string;
  end_time: string;
  break_minutes: number;
  hours: number;
  worked: boolean;
};

export type JoinApprovalBody = {
  required: boolean;
};

export type JoinRequestDto = {
  id: number;
  display_name: string;
  requested_at: string;
};

export type JoinTeamBody = {
  invite_code: string;
  display_name: string | null;
};

export type KnownWorkerDto = {
  user_id: number;
  name: string;
  avatar_kind: string | null;
  avatar_data: string | null;
  times_worked: number;
  last_worked: string;
  rating: number | null;
  rating_count: number;
  phone: string | null;
  telegram: string | null;
};

export type LeaveDecisionDto = {
  approve: boolean;
  note: string | null;
};

export type LeaveDto = {
  id: number;
  user_id: number;
  user_name: string;
  from: string;
  to: string;
  days: number;
  reason: string | null;
  status: string;
  decided_by: string | null;
  decided_on: string | null;
  decision_note: string | null;
  mine: boolean;
  can_decide: boolean;
  can_revoke: boolean;
  can_withdraw: boolean;
};

export type LeaveRevokeDto = {
  note: string | null;
};

export type LeaveSaveDto = {
  from: string | null;
  to: string | null;
  reason: string | null;
};

export type LetterDto = {
  on: boolean;
};

export type LinkCodeRequest = {
  language: string | null;
};

export type LinkGoogleBody = {
  credential: string;
};

export type LocationCreateDto = {
  name: string;
  address: string | null;
  colour: string;
  pay_period: string;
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
  currency: string | null;
  sales_pay_period: string | null;
  sales_pay_day: number;
  sales_pay_anchor: string | null;
  latitude: number | null;
  longitude: number | null;
  auto_break_after_hours: number;
  auto_break_minutes: number;
  minimum_hourly: number;
  commute_minutes: number;
  commute_cost: number;
  city: string | null;
  premiums_stack: boolean | null;
};

export type LocationDto = {
  id: number;
  name: string;
  address: string | null;
  colour: string;
  pay_period: string;
  pay_day: number;
  pay_anchor: string;
  current_period_from: string;
  current_period_to: string;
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
  currency: string;
  archived: boolean;
  sales_pay_period: string;
  sales_pay_day: number;
  sales_pay_anchor: string;
  latitude: number | null;
  longitude: number | null;
  auto_break_after_hours: number;
  auto_break_minutes: number;
  minimum_hourly: number;
  commute_minutes: number;
  commute_cost: number;
  city: string;
  premiums_stack: boolean;
};

export type LocationTotalDto = {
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
  per_hour: number;
  tax: number;
  net: number;
  holiday: number;
  currency: string;
  commute: CommuteDto | null;
};

export type LoginDto = {
  login: string;
  password: string;
};

export type LogoutDto = {
  refresh_token: string | null;
  device_token: string | null;
};

export type LogoutResultDto = {
  revoked: number;
};

export type MarketReadingDto = {
  median: number | null;
  low: number | null;
  high: number | null;
  employers: number | null;
  listings: number | null;
  mine: number | null;
  standing: string | null;
};

export type MeDto = {
  id: number;
  login: string;
};

export type MembershipBody = {
  display_name: string | null;
  colour: string | null;
  share_earnings: boolean | null;
  private_by_default: boolean | null;
  trainee: boolean | null;
  trial_ends_on: string | null;
  share_gigs: boolean | null;
};

export type MembershipDto = {
  member_id: number;
  display_name: string;
  colour: string;
  share_earnings: boolean;
  private_by_default: boolean;
  trainee: boolean;
  trial_ends_on: string | null;
  share_gigs: boolean;
  location_id: number | null;
};

export type MoneyQuery = {
  mark: string | null;
  before: boolean | null;
  decimals: number | null;
  group: boolean | null;
  base: string | null;
};

export type MonthTotalDto = {
  month: string;
  from: string;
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
};

export type MonthlyDto = {
  months: MonthTotalDto[];
  days: DayEarnedDto[];
};

export type NoSeekerDto = Record<string, never>;

export type NoTaxProfileDto = {
  profile: TaxProfileReadDto | null;
};

export type NoteDto = {
  note: string | null;
};

export type OwnerBody = {
  user_id: number;
};

export type ParsedShiftDto = {
  date: string;
  name: string;
  start: string | null;
  end: string | null;
  outside: boolean;
};

export type PayPeriodDto = {
  location_id: number;
  location_name: string;
  colour: string;
  period_from: string;
  period_to: string;
  due_on: string;
  expected: number;
  paid: number;
  difference: number;
  hours: number;
  status: string;
  days_late: number;
  stream: string;
  settled: string | null;
  settled_note: string | null;
  paid_advance: number;
  currency: string;
};

export type PayoutCreateDto = {
  period_from: string | null;
  period_to: string | null;
  amount: number;
  received_on: string | null;
  note: string | null;
  location_id: number | null;
  stream: string | null;
  kind: string | null;
};

export type PayoutDto = {
  id: number;
  period_from: string;
  period_to: string;
  amount: number;
  received_on: string;
  note: string | null;
  location_id: number | null;
  location_name: string | null;
  stream: string;
  kind: string;
  currency: string;
  rate_to_base: number | null;
  rate_on: string | null;
};

export type PayoutsWipedDto = {
  deleted: number;
};

export type PayslipCheckDto = {
  location_id: number;
  location_name: string;
  currency: string;
  period_from: string;
  period_to: string;
  hours: number;
  days_worked: number;
  lines: PayslipLineDto[];
  gross: number;
  net: number;
  holiday_accrued: number;
  stream: string;
};

export type PayslipLineDto = {
  kind: string;
  amount: number;
  formula: string;
  hours: number;
  deducted: boolean;
};

export type PendingReviewDto = {
  listing_id: number;
  listing_title: string;
  date: string;
  target_user_id: number;
  target_name: string;
  by_employer: boolean;
};

export type PlaceBody = {
  location_id: number | null;
};

export type PlaceWeatherDto = {
  location_id: number;
  place: string;
  wet_days: number;
  dry_days: number;
  wet_per_hour: number;
  dry_per_hour: number;
  percent: number;
  worth: boolean;
};

export type PlannerBoardDto = {
  members: PlannerMemberDto[];
  assignments: AssignmentDto[];
  can_plan: boolean;
  can_grant: boolean;
  blocked: AvailabilityDto[];
  coverage: CoverageDayDto[];
};

export type PlannerMemberDto = {
  user_id: number;
  display_name: string;
  colour: string;
  is_owner: boolean;
  is_manager: boolean;
};

export type PlannerWhoDto = {
  free: PlannerWhoRowDto[];
  busy: PlannerWhoRowDto[];
  away: PlannerWhoRowDto[];
  out: PlannerWhoRowDto[];
};

export type PlannerWhoRowDto = {
  user_id: number;
  name: string;
  colour: string;
  detail: string | null;
  trainee: boolean;
};

export type PoolDto = {
  date: string;
  amount: number;
  entered_by: string | null;
  shares: PoolShareDto[];
  unallocated: number;
};

export type PoolSaveDto = {
  date: string | null;
  amount: number;
};

export type PoolShareDto = {
  user_id: number;
  name: string;
  percent: number;
  amount: number;
  mine: boolean;
};

export type PresetsDto = {
  colours: string[];
};

export type ProfileDto = {
  id: number;
  login: string;
  first_name: string;
  last_name: string | null;
  has_password: boolean;
  google_linked: boolean;
  created_at: string;
  monthly_goal: number | null;
  avatar_kind: string | null;
  avatar_data: string | null;
  contact_phone: string | null;
  contact_telegram: string | null;
  email: string | null;
  rest_hours: number;
  two_factor: boolean;
  monthly_letter: boolean;
  colour_presets: string[] | null;
  is_demo: boolean;
  model_wording: boolean;
  photo_reading: boolean;
};

export type PublishResultDto = {
  published: number;
  people: number;
};

export type PushCheckAnswer = {
  kept: boolean;
};

export type PushCheckDto = {
  endpoint: string;
};

export type PushKeyDto = {
  key: string;
};

export type PushSubscribeDto = {
  endpoint: string;
  p256dh: string;
  auth: string;
  time_zone: string;
  language: string;
  notify_tomorrow: boolean;
  notify_unclosed: boolean;
  notify_payday: boolean;
  notify_digest: boolean;
  notify_overtime: boolean;
  notify_at: string;
};

export type PushUnsubscribeDto = {
  endpoint: string;
};

export type RaiseCaseDto = {
  location_id: number;
  location_name: string;
  months_here: number;
  months_since_raise: number;
  per_hour: number;
  points: string[];
  worth_asking: boolean;
  message: string | null;
  weakness: string | null;
};

export type RaiseDto = {
  shift_id: number;
  shift_name: string;
  location_name: string | null;
  on: string;
  before: number;
  after: number;
  period: string;
  worth_since: number;
  days_ago: number;
};

export type RateUsedDto = {
  code: string;
  rate: string;
  on: string;
  market: string | null;
  market_on: string | null;
};

export type ReceiptReadDto = {
  amount: number | null;
  date: string | null;
  merchant: string | null;
  currency: string | null;
};

export type ReconciliationDto = {
  periods: PayPeriodDto[];
  shortfalls: ShortfallDto[];
  awaited: number;
  overdue: number;
  unrecorded: UnrecordedDto[];
};

export type RecordGapDto = {
  kind: string;
  count: number;
  sample: string[];
  hurts: string;
};

export type ReferralDto = {
  code: string | null;
  invited: number;
};

export type RefreshDto = {
  refresh_token: string;
  attempt: string | null;
};

export type RegisterDto = {
  login: string;
  password: string;
  first_name: string;
  last_name: string | null;
  referral: string | null;
};

export type RenameTeamBody = {
  name: string | null;
};

export type ReputationDto = {
  worker_rating: number | null;
  worker_count: number;
  employer_rating: number | null;
  employer_count: number;
  latest: ReviewDto[];
};

export type ResetBody = {
  token: string | null;
  password: string | null;
};

export type RestDto = {
  rest_hours: number;
};

export type RestWindowDto = {
  ended: string;
  resumed: string;
  hours: number;
  short: boolean;
};

export type RestWindowsDto = {
  threshold: number;
  windows: RestWindowDto[];
  short_count: number;
  shortest: number | null;
};

export type ReviewDto = {
  id: number;
  author_user_id: number;
  author_name: string;
  by_employer: boolean;
  rating: number;
  chips: string[];
  text: string | null;
  created_at: string;
};

export type ReviewSaveDto = {
  target_user_id: number;
  rating: number;
  chips: string[] | null;
  text: string | null;
};

export type RosterCellClearDto = {
  person_id: number;
  date: string | null;
};

export type RosterCellSetDto = {
  person_id: number;
  date: string | null;
  start_time: string | null;
  end_time: string | null;
  position_id: number | null;
};

export type RosterCellsDto = {
  set: RosterCellSetDto[] | null;
  clear: RosterCellClearDto[] | null;
};

export type RosterClearedDto = {
  cleared: number;
  from: string;
};

export type RosterDto = {
  id: number;
  title: string;
  share_slug: string | null;
  venue_hours: WeekHoursDto[];
  positions: RosterPositionDto[];
  people: RosterPersonDto[];
};

export type RosterFillDto = {
  month: string | null;
};

export type RosterFilledDto = {
  added: number;
  kept: number;
  skipped: number;
  from: string;
};

export type RosterHoursDto = {
  mode: string | null;
  start_time: string | null;
  end_time: string | null;
  week_hours: WeekHoursDto[] | null;
};

export type RosterMonthDto = {
  id: number;
  title: string;
  share_slug: string | null;
  month: string;
  venue_hours: WeekHoursDto[];
  positions: RosterPositionDto[];
  people: RosterPersonDto[];
  shifts: RosterShiftDto[];
};

export type RosterPatternDto = {
  kind: string | null;
  weekdays: number[] | null;
  on: number | null;
  off: number | null;
  from: string | null;
};

export type RosterPersonDto = {
  id: number;
  name: string;
  position_id: number | null;
  position: string | null;
  colour: string;
  hours: RosterHoursDto;
  pattern: RosterPatternDto;
  position_ids: number[];
};

export type RosterPersonSaveDto = {
  name: string | null;
  position: string | null;
  colour: string | null;
  position_id: number | null;
  hours: RosterHoursDto | null;
  pattern: RosterPatternDto | null;
  position_ids: number[] | null;
};

export type RosterPersonSavedDto = {
  id: number;
  name: string;
  position_id: number | null;
  position: string | null;
  colour: string;
  hours: RosterHoursDto;
  pattern: RosterPatternDto;
  position_ids: number[];
  restamped: number;
};

export type RosterPositionDto = {
  id: number;
  name: string;
  hours: RosterHoursDto;
};

export type RosterPositionSaveDto = {
  name: string | null;
  hours: RosterHoursDto | null;
};

export type RosterPositionSavedDto = {
  id: number;
  name: string;
  hours: RosterHoursDto;
  restamped: number;
};

export type RosterRepeatDto = {
  month: string | null;
};

export type RosterRepeatedDto = {
  added: number;
  kept: number;
};

export type RosterRestampedDto = {
  restamped: number;
};

export type RosterSaveDto = {
  title: string | null;
};

export type RosterShareDto = {
  share_slug: string;
};

export type RosterShiftDto = {
  person_id: number;
  date: string;
  start_time: string | null;
  end_time: string | null;
  position_id: number | null;
};

export type RosterVenueSaveDto = {
  venue_hours: WeekHoursDto[] | null;
};

export type RosterVenueSavedDto = {
  venue_hours: WeekHoursDto[];
  restamped: number;
};

export type RotaDayDto = {
  date: string;
  on_shift: number;
  free: string[];
  hours: number;
  cover_requests: number;
  earned: number | null;
};

export type RotaDto = {
  team_id: number;
  team_name: string;
  members: RotaMemberDto[];
  entries: RotaEntryDto[];
  days: RotaDayDto[];
  gig_outings: RotaGigDto[];
  needs_second_factor: boolean;
};

export type RotaEntryDto = {
  day_shift_id: number;
  member_id: number;
  date: string;
  shift_name: string;
  symbol: string | null;
  colour: string | null;
  member_colour: string;
  start_time: string;
  end_time: string;
  hours: number;
  worked: boolean;
  needs_cover: boolean;
  is_mine: boolean;
  visibility: string | null;
  pay: number | null;
  offers: RotaOfferDto[];
  in_swap: boolean;
};

export type RotaGigDto = {
  member_id: number;
  date: string;
  start: string;
  end: string;
  only_you: boolean;
};

export type RotaMemberDto = {
  member_id: number;
  display_name: string;
  is_you: boolean;
  colour: string;
  hours: number;
  days: number;
  cover_requests: number;
  shares_earnings: boolean;
  trainee: boolean;
  earned: number | null;
  hidden: number | null;
  private_by_default: boolean | null;
  trial_ends_on: string | null;
  share_gigs: boolean | null;
  location_id: number | null;
};

export type RotaOfferDto = {
  offer_id: number;
  member_id: number;
  display_name: string;
  is_you: boolean;
  accepted: boolean;
};

export type SalesCreateDto = {
  name: string;
  price: number;
  percentage: number | null;
};

export type SalesDto = {
  id: number;
  name: string;
  price: number;
  percentage: number | null;
  archived: boolean;
};

export type SaveDto = {
  name: string;
  year: number;
  percent: number | null;
  fixed_monthly: number | null;
  social_monthly: number | null;
  annual_limit: number | null;
  basis: string | null;
};

export type ScheduleReadDto = {
  days: ParsedShiftDto[];
};

export type ScreenOpensDto = {
  from: string;
  to: string;
  screens: ScreenTally[];
};

export type ScreenTally = {
  screen: string;
  opens: number;
};

export type SecondFactorBody = {
  ticket: string;
  code: string;
};

export type SeekerContactDto = {
  phone: string | null;
  telegram: string | null;
};

export type SeekerDto = {
  id: number;
  user_id: number;
  name: string;
  avatar_kind: string | null;
  avatar_data: string | null;
  categories: string[];
  employment: string;
  city: string;
  about: string | null;
  availability: string | null;
  pay_amount: number | null;
  pay_period: string | null;
  phone: string | null;
  telegram: string | null;
  is_active: boolean;
  is_me: boolean;
  worker_rating: number | null;
  worker_count: number;
  updated_at: string;
  hidden: boolean;
};

export type SeekerSaveDto = {
  categories: string[] | null;
  employment: string | null;
  city: string | null;
  about: string | null;
  availability: string | null;
  pay_amount: number | null;
  pay_period: string | null;
  phone: string | null;
  telegram: string | null;
  is_active: boolean;
};

export type SeenDto = {
  screen: string | null;
};

export type ServiceCheckDto = {
  name: string;
  ok: boolean;
  latency_ms: number | null;
};

export type ServiceStatusDto = {
  ok: boolean;
  checked_at: string;
  uptime_seconds: number;
  version: string;
  build: string;
  services: ServiceCheckDto[];
};

export type SessionsDto = {
  sessions: AccountSession[];
};

export type SetManagerBody = {
  is_manager: boolean;
};

export type SettlePeriodDto = {
  location_id: number;
  period_from: string;
  stream: string;
  kind: string | null;
  note: string | null;
};

export type ShiftCreateDto = {
  name: string;
  symbol: string | null;
  location_id: number | null;
  start_time: string;
  end_time: string;
  salary_period: string;
  salary_amount: number | null;
  break_minutes: number;
  colour: string | null;
  revenue_percent: number | null;
  tip_source: string | null;
  tip_pool_percent: number | null;
  paints_day: boolean;
  week_hours: WeekHoursDto[] | null;
  auto_clock: boolean | null;
};

export type ShiftDto = {
  id: number;
  name: string;
  symbol: string | null;
  start_time: string;
  end_time: string;
  salary_period: string;
  salary_amount: number | null;
  revenue_percent: number | null;
  tip_source: string;
  tip_pool_percent: number | null;
  break_minutes: number;
  hours: number;
  location_id: number | null;
  location_name: string | null;
  location_colour: string | null;
  colour: string | null;
  effective_colour: string | null;
  paints_day: boolean;
  archived: boolean;
  week_hours: WeekHoursDto[];
  auto_clock: boolean;
};

export type ShortfallDto = {
  location_id: number;
  location_name: string;
  periods: number;
  total_short: number;
  since: string;
  stream: string;
  kind: string;
};

export type StopItemDto = {
  id: number;
  kind: string;
  name: string;
  raised_by: string;
  raised_on: string;
  days: number;
  cleared: boolean;
};

export type StopItemSaveDto = {
  kind: string | null;
  name: string | null;
};

export type StruckDayDto = {
  date: string;
  shifts: DayShiftDto[];
  sales: DaySaleDto[];
  tips: number | null;
  tips_cash: number | null;
  tip_pool: number | null;
  tip_out: number;
  deductions: number;
  deduction_reason: string | null;
  note: string | null;
  colour: string | null;
  below_floor: boolean;
  hours: number;
  earned: number;
  planned: number;
  version: number;
  fine: number;
  premium: number;
  overtime: number | null;
  salary: number | null;
  changed: boolean;
};

export type SwapDto = {
  id: number;
  mine: boolean;
  proposer_name: string;
  target_name: string;
  proposer_date: string;
  proposer_shift: string;
  proposer_start: string;
  proposer_end: string;
  target_date: string;
  target_shift: string;
  target_start: string;
  target_end: string;
  note: string | null;
  status: string;
  created_at: string;
};

export type SwapProposeDto = {
  my_day_shift_id: number;
  their_day_shift_id: number;
  note: string | null;
};

export type TaxProfileReadDto = {
  name: string;
  year: number;
  percent: number | null;
  fixed_monthly: number | null;
  social_monthly: number | null;
  annual_limit: number | null;
  basis: string;
};

export type TaxProfileSavedDto = {
  name: string;
  year: number;
};

export type TaxReadingDto = {
  profile: TaxProfileReadDto;
  income: number;
  on_income: number | null;
  flat: number | null;
  social: number | null;
  total: number;
  limit_used: number | null;
  limit_on: string | null;
  fell_back_to_earned: boolean;
  currency: string;
  currencies: string[];
  unconverted: string[];
};

export type TeamDto = {
  id: number;
  name: string;
  is_owner: boolean;
  member_count: number;
  invite_code: string | null;
  invite_code_expires_at: string | null;
  join_approval: boolean | null;
  join_requests: number | null;
  pending: boolean;
};

export type TeamMemberDto = {
  user_id: number;
  display_name: string;
  colour: string;
  is_owner: boolean;
  is_manager: boolean;
  is_you: boolean;
  joined_at: string;
  can_remove: boolean;
  location_id: number | null;
};

export type TelegramLinkCodeDto = {
  code: string;
  start: string;
  bot: string;
};

export type TelegramStatusDto = {
  linked: boolean;
  bot: string;
  chat: string | null;
  linked_at: string | null;
};

export type TipJarDto = {
  percent: number;
  goal: number;
};

export type TipJarStateDto = {
  percent: number;
  goal: number;
  tips_since: number;
  saved: number;
  days: number;
  from: string | null;
  reaches: string | null;
};

export type TwoFactorChallengeDto = {
  two_factor_required: boolean;
  ticket: string;
};

export type TwoFactorSetupDto = {
  secret: string;
  otpauth_url: string;
};

export type UnrecordedDto = {
  location_id: number;
  location_name: string;
  periods: number;
  since: string;
  stream: string;
};

export type UpdateProfileBody = {
  first_name: string;
  last_name: string | null;
};

export type VisibilityBody = {
  visible: boolean | null;
};

export type WaitingDto = {
  team_id: number;
  team_name: string;
  requested_at: string;
};

export type WeatherEffectDto = {
  places: PlaceWeatherDto[];
};

export type WebhookDto = {
  id: number;
  name: string;
  kind: string;
  url_path: string;
  token: string;
  secret: string;
  active: boolean;
  default_shift_id: number | null;
  default_shift_name: string | null;
  mapping: string | null;
  signature_header: string | null;
  signature_secret: string | null;
  created_at: string;
  last_delivery_at: string | null;
  recent_applied: number;
  recent_failed: number;
};

export type WebhookSaveDto = {
  name: string;
  kind: string;
  active: boolean;
  default_shift_id: number | null;
  mapping: string | null;
  signature_header: string | null;
  signature_secret: string | null;
};

export type WeekHoursDto = {
  weekday: number;
  start_time: string;
  end_time: string;
};

export type WorkHistoryDto = {
  shifts: number;
  hours: number;
  months: number;
  first_month: string | null;
  last_month: string | null;
  places: WorkHistoryPlaceDto[];
  roles: string[];
  by_month: WorkHistoryMonthDto[];
};

export type WorkHistoryMonthDto = {
  month: string;
  days: number;
  shifts: number;
  hours: number;
  earned: number | null;
  per_hour: number | null;
};

export type WorkHistoryPlaceDto = {
  name: string;
  from: string;
  to: string;
  shifts: number;
  hours: number;
  per_hour: number | null;
  currency: string;
};

export type ZoneTotalDto = {
  zone: string;
  hours: number;
  tips: number;
  tips_per_hour: number;
  shifts: number;
};
