namespace Shifter.Application.Common.Exceptions;

/// <summary>
/// Every machine name a refusal may carry in the envelope's <c>code</c>, for a client to answer in the reader's
/// language rather than show the server's English. The same list is <c>shared/errors.ts</c>, which both clients
/// translate from; a test holds the two to each other and to the codes thrown in <c>server/src</c>.
/// </summary>
/// <remarks>A code names what happened, not the words: the message beside it may be reworded freely, and a
/// client that knows the code goes on saying the same thing. A code once shipped keeps its meaning, since a
/// build in somebody's pocket reads it.</remarks>
public static class ErrorCodes
{
    public const string RequestMalformed = "request.malformed";
    public const string RequestInvalid = "request.invalid";
    public const string RequestNotFound = "request.not_found";
    public const string RequestConflict = "request.conflict";
    public const string RequestTooLarge = "request.too_large";

    public const string RouteUnknown = "route.unknown";
    public const string RouteMethod = "route.method";

    public const string RateLimited = "rate.limited";

    public const string ServerError = "server.error";

    public const string ConflictDuplicate = "conflict.duplicate";

    public const string AuthRequired = "auth.required";
    public const string AuthForbidden = "auth.forbidden";
    public const string AuthClaims = "auth.claims";
    public const string AuthNoAccount = "auth.no_account";
    public const string AuthInvalid = "auth.invalid";
    public const string AuthLocked = "auth.locked";
    public const string AuthEmpty = "auth.empty";
    public const string AuthLoginLength = "auth.login_length";
    public const string AuthLoginChars = "auth.login_chars";
    public const string AuthLoginTaken = "auth.login_taken";
    public const string AuthLoginNone = "auth.login_none";
    public const string AuthPasswordShort = "auth.password.short";
    public const string AuthPasswordLong = "auth.password.long";
    public const string AuthCurrent = "auth.current";
    public const string AuthNotSaved = "auth.not_saved";
    public const string AuthRefresh = "auth.refresh";
    public const string AuthRefreshEmpty = "auth.refresh_empty";
    public const string AuthGoogleEmpty = "auth.google_empty";
    public const string AuthGoogleUnverified = "auth.google_unverified";
    public const string AuthGoogleOff = "auth.google_off";
    public const string AuthFirstName = "auth.first_name";
    public const string AuthCode = "auth.code";
    public const string AuthTicket = "auth.ticket";
    public const string AuthTwoFactorOn = "auth.two_factor_on";
    public const string AuthTwoFactorOff = "auth.two_factor_off";
    public const string AuthTwoFactorSetup = "auth.two_factor_setup";
    public const string AuthReset = "auth.reset";
    public const string AuthLinkIncomplete = "auth.link_incomplete";

    public const string RangeOrder = "range.order";
    public const string RangeTooLong = "range.too_long";
    public const string RangeOutside = "range.outside";

    public const string DateFormat = "date.format";

    public const string TimeFormat = "time.format";
    public const string TimeSame = "time.same";
    public const string TimeStartMissing = "time.start_missing";
    public const string TimePair = "time.pair";

    public const string ColourFormat = "colour.format";

    public const string FieldRequired = "field.required";
    public const string FieldTooLong = "field.too_long";
    public const string FieldChoice = "field.choice";
    public const string FieldLength = "field.length";
    public const string FieldCharacter = "field.character";

    public const string MoneyTooLarge = "money.too_large";
    public const string MoneyNegative = "money.negative";
    public const string MoneyPositive = "money.positive";

    public const string CurrencyFormat = "currency.format";
    public const string CurrencyUnknown = "currency.unknown";

    public const string LocationInUse = "location.in_use";
    public const string LocationMissing = "location.missing";
    public const string LocationCoordinates = "location.coordinates";
    public const string LocationOvertimeHours = "location.overtime_hours";
    public const string LocationOvertimeRate = "location.overtime_rate";
    public const string LocationMultiplier = "location.multiplier";
    public const string LocationBreakThreshold = "location.break_threshold";
    public const string LocationBreakLong = "location.break_long";
    public const string LocationJourneyLong = "location.journey_long";

    public const string ConsentPhoto = "consent.photo";

    public const string ReaderUnavailable = "reader.unavailable";

    public const string DayChanged = "day.changed";
    public const string DayNoteLong = "day.note_long";
    public const string DayTipsNegative = "day.tips_negative";
    public const string DayCashTips = "day.cash_tips";
    public const string DayDeductionsNegative = "day.deductions_negative";
    public const string DayMissing = "day.missing";

    public const string DaysNone = "days.none";
    public const string DaysTooMany = "days.too_many";
    public const string DaysMode = "days.mode";

    public const string ShiftMissing = "shift.missing";

    public const string SalesDuplicate = "sales.duplicate";
    public const string SalesMissing = "sales.missing";
    public const string SalesPositionMissing = "sales.position_missing";
    public const string SalesInUse = "sales.in_use";

    public const string TeamMissing = "team.missing";
    public const string TeamCodeEmpty = "team.code_empty";
    public const string TeamCodeUnknown = "team.code_unknown";
    public const string TeamCodeBusy = "team.code_busy";
    public const string TeamFull = "team.full";
    public const string TeamQueueFull = "team.queue_full";
    public const string TeamOwnerOnly = "team.owner_only";
    public const string TeamManagersOnly = "team.managers_only";
    public const string TeamTrialRange = "team.trial_range";
    public const string TeamRequestMissing = "team.request_missing";
    public const string TeamRequestAnswered = "team.request_answered";
    public const string TeamLeft = "team.left";
    public const string TeamChanged = "team.changed";
    public const string TeamNotMember = "team.not_member";
    public const string TeamOwnerStays = "team.owner_stays";
    public const string TeamRemoveForbidden = "team.remove_forbidden";
    public const string TeamOwnerAlready = "team.owner_already";

    public const string SwapWorked = "swap.worked";
    public const string SwapPast = "swap.past";
    public const string SwapGone = "swap.gone";
    public const string SwapAnswered = "swap.answered";
    public const string SwapBusy = "swap.busy";
    public const string SwapEmpty = "swap.empty";
    public const string SwapOwn = "swap.own";
    public const string SwapNotAsked = "swap.not_asked";
    public const string SwapForeign = "swap.foreign";
    public const string SwapMissing = "swap.missing";

    public const string CoverGone = "cover.gone";
    public const string CoverOwn = "cover.own";
    public const string CoverNotAsked = "cover.not_asked";
    public const string CoverWorked = "cover.worked";
    public const string CoverOffered = "cover.offered";
    public const string CoverOfferMissing = "cover.offer_missing";
    public const string CoverOfferForeign = "cover.offer_foreign";
    public const string CoverNotYours = "cover.not_yours";

    public const string LeaveAnswered = "leave.answered";
    public const string LeavePast = "leave.past";
    public const string LeaveTooLong = "leave.too_long";
    public const string LeaveOverlap = "leave.overlap";
    public const string LeaveOwn = "leave.own";
    public const string LeaveReason = "leave.reason";
    public const string LeaveMissing = "leave.missing";
    public const string LeaveForeign = "leave.foreign";

    public const string GigMissing = "gig.missing";
    public const string GigClosed = "gig.closed";
    public const string GigReported = "gig.reported";
    public const string GigMonthForFreelance = "gig.month_for_freelance";
    public const string GigSlots = "gig.slots";
    public const string GigStatus = "gig.status";
    public const string GigCategory = "gig.category";
    public const string GigTradesNone = "gig.trades_none";
    public const string GigPayPeriod = "gig.pay_period";
    public const string GigEmployment = "gig.employment";
    public const string GigSameMinute = "gig.same_minute";
    public const string GigPayNegative = "gig.pay_negative";
    public const string GigPercentRange = "gig.percent_range";
    public const string GigPayNone = "gig.pay_none";
    public const string GigPhotosFew = "gig.photos_few";
    public const string GigPhotosMany = "gig.photos_many";
    public const string GigPhotoFormat = "gig.photo_format";
    public const string GigPhotoHeavy = "gig.photo_heavy";
    public const string GigPhotoTiny = "gig.photo_tiny";
    public const string GigPhotoUnknown = "gig.photo_unknown";
    public const string GigDemoReply = "gig.demo_reply";
    public const string GigDemoContacts = "gig.demo_contacts";
    public const string GigNotOpen = "gig.not_open";
    public const string GigOwn = "gig.own";
    public const string GigAnswered = "gig.answered";
    public const string GigNotAnswered = "gig.not_answered";
    public const string GigReplyMissing = "gig.reply_missing";
    public const string GigReplyContacts = "gig.reply_contacts";
    public const string GigCallStranger = "gig.call_stranger";
    public const string GigOffBoard = "gig.off_board";
    public const string GigTheyAnswered = "gig.they_answered";
    public const string GigRating = "gig.rating";
    public const string GigReviewEarly = "gig.review_early";
    public const string GigReviewUntaken = "gig.review_untaken";
    public const string GigReviewVenue = "gig.review_venue";
    public const string GigReviewSides = "gig.review_sides";
    public const string GigReviewed = "gig.reviewed";
    public const string GigProfileMissing = "gig.profile_missing";
    public const string GigCardMissing = "gig.card_missing";
    public const string GigCardContacts = "gig.card_contacts";
    public const string GigSelf = "gig.self";
    public const string GigReviewMissing = "gig.review_missing";
    public const string GigReportMissing = "gig.report_missing";
    public const string GigBanAdmin = "gig.ban_admin";

    public const string SaveFailed = "save.failed";

    public const string PercentRange = "percent.range";

    public const string WeekdayRange = "weekday.range";
    public const string WeekdayRepeated = "weekday.repeated";

    public const string MonthFormat = "month.format";
    public const string MonthDay = "month.day";

    public const string YearFormat = "year.format";

    public const string HoursRange = "hours.range";

    public const string BreakNegative = "break.negative";
    public const string BreakLong = "break.long";

    public const string TimezoneUnknown = "timezone.unknown";

    public const string EmailFormat = "email.format";
    public const string EmailTaken = "email.taken";
    public const string EmailNone = "email.none";

    public const string AccountConfirmLogin = "account.confirm_login";

    public const string SessionMissing = "session.missing";

    public const string GoogleNotLinked = "google.not_linked";
    public const string GooglePasswordFirst = "google.password_first";
    public const string GoogleLinked = "google.linked";
    public const string GoogleTaken = "google.taken";

    public const string AvatarPhoto = "avatar.photo";
    public const string AvatarPreset = "avatar.preset";
    public const string AvatarWeave = "avatar.weave";

    public const string AssistantQuestionUnknown = "assistant.question_unknown";
    public const string AssistantEmpty = "assistant.empty";
    public const string AssistantLong = "assistant.long";
    public const string AssistantRange = "assistant.range";

    public const string DocumentMissing = "document.missing";

    public const string EventMissing = "event.missing";
    public const string EventTemplateMissing = "event.template_missing";
    public const string EventRepeatDays = "event.repeat_days";

    public const string ExpenseRuleMissing = "expense.rule_missing";
    public const string ExpenseMissing = "expense.missing";

    public const string GoalMissing = "goal.missing";

    public const string PayoutMissing = "payout.missing";
    public const string PayoutPeriod = "payout.period";
    public const string PayoutReceived = "payout.received";

    public const string ImportMapping = "import.mapping";
    public const string ImportPhotoHeavy = "import.photo_heavy";
    public const string ImportPhotoFormat = "import.photo_format";
    public const string ImportFileHeavy = "import.file_heavy";
    public const string ImportRotaName = "import.rota_name";
    public const string ImportLegacy = "import.legacy";
    public const string ImportUnreadable = "import.unreadable";
    public const string ImportTooLarge = "import.too_large";
    public const string ImportEmpty = "import.empty";
    public const string ImportDateColumn = "import.date_column";
    public const string ImportPhotoLimit = "import.photo_limit";

    public const string PapersEmpty = "papers.empty";

    public const string PushAddress = "push.address";
    public const string PushKeys = "push.keys";
    public const string PushTaken = "push.taken";
    public const string PushToken = "push.token";
    public const string PushSecret = "push.secret";

    public const string RosterMissing = "roster.missing";
    public const string RosterPersonMissing = "roster.person_missing";
    public const string RosterPositionMissing = "roster.position_missing";
    public const string RosterTooMany = "roster.too_many";
    public const string RosterPositionTaken = "roster.position_taken";
    public const string RosterPositionsMany = "roster.positions_many";
    public const string RosterPeopleMany = "roster.people_many";
    public const string RosterMonthOver = "roster.month_over";
    public const string RosterCellsMany = "roster.cells_many";
    public const string RosterCellEmpty = "roster.cell_empty";
    public const string RosterWeekdaysNone = "roster.weekdays_none";
    public const string RosterCycle = "roster.cycle";

    public const string PlannerLeadsOnly = "planner.leads_only";
    public const string PlannerStopMissing = "planner.stop_missing";
    public const string PlannerPeopleRange = "planner.people_range";
    public const string PlannerOverlap = "planner.overlap";
    public const string PlannerAssignmentMissing = "planner.assignment_missing";
    public const string PlannerNotDraft = "planner.not_draft";
    public const string PlannerAssignmentForeign = "planner.assignment_foreign";
    public const string PlannerAssignmentClosed = "planner.assignment_closed";
    public const string PlannerOwnerPlans = "planner.owner_plans";

    public const string WebhookMissing = "webhook.missing";
    public const string WebhookBodyEmpty = "webhook.body_empty";
    public const string WebhookMappingJson = "webhook.mapping_json";
    public const string WebhookMappingDivide = "webhook.mapping_divide";
    public const string WebhookMappingPath = "webhook.mapping_path";
    public const string WebhookPayloadRoot = "webhook.payload_root";
    public const string WebhookPayloadSales = "webhook.payload_sales";
    public const string WebhookPayloadLines = "webhook.payload_lines";
    public const string WebhookPositionUnnamed = "webhook.position_unnamed";
    public const string WebhookPositionQuantity = "webhook.position_quantity";
    public const string WebhookPayloadNumber = "webhook.payload_number";
    public const string WebhookPayloadMissing = "webhook.payload_missing";
    public const string WebhookPayloadDate = "webhook.payload_date";
    public const string WebhookPayloadTime = "webhook.payload_time";
    public const string WebhookDeliveryMissing = "webhook.delivery_missing";
    public const string WebhookReplayTruncated = "webhook.replay_truncated";
    public const string WebhookTryEmpty = "webhook.try_empty";
    public const string WebhookSignaturePair = "webhook.signature_pair";
    public const string WebhookAddressBusy = "webhook.address_busy";
    public const string WebhookSignature = "webhook.signature";
    public const string WebhookKindNone = "webhook.kind_none";
    public const string WebhookNothingMatched = "webhook.nothing_matched";
    public const string WebhookCatalogueUnknown = "webhook.catalogue_unknown";
    public const string WebhookTemplateUnknown = "webhook.template_unknown";
    public const string WebhookTemplateNone = "webhook.template_none";
    public const string WebhookTemplateGone = "webhook.template_gone";
    public const string WebhookPayloadJson = "webhook.payload_json";

    public const string RestRange = "rest.range";

    public const string DraftDays = "draft.days";
}
