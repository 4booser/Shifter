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

    public const string ColourFormat = "colour.format";

    public const string FieldRequired = "field.required";
    public const string FieldTooLong = "field.too_long";

    public const string MoneyTooLarge = "money.too_large";

    public const string CurrencyFormat = "currency.format";
    public const string CurrencyUnknown = "currency.unknown";

    public const string LocationInUse = "location.in_use";

    public const string ConsentPhoto = "consent.photo";

    public const string ReaderUnavailable = "reader.unavailable";

    public const string DayChanged = "day.changed";
    public const string DayNoteLong = "day.note_long";
    public const string DayTipsNegative = "day.tips_negative";
    public const string DayCashTips = "day.cash_tips";
    public const string DayDeductionsNegative = "day.deductions_negative";

    public const string DaysNone = "days.none";
    public const string DaysTooMany = "days.too_many";
    public const string DaysMode = "days.mode";

    public const string ShiftMissing = "shift.missing";

    public const string SalesDuplicate = "sales.duplicate";
    public const string SalesMissing = "sales.missing";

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

    public const string SwapWorked = "swap.worked";
    public const string SwapPast = "swap.past";
    public const string SwapGone = "swap.gone";
    public const string SwapAnswered = "swap.answered";
    public const string SwapBusy = "swap.busy";

    public const string CoverGone = "cover.gone";

    public const string LeaveAnswered = "leave.answered";
    public const string LeavePast = "leave.past";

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
}
