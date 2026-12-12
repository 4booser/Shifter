using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Common.Exceptions;
using Shifter.Domain.Entities;

namespace Shifter.Application.Features.business.Services;

/// <summary>What a day's own figures must be to be kept, asked by the day panel's save and by the spreadsheet import alike.</summary>
public static class DayRules
{
    /// <summary>The longest note a day keeps.</summary>
    public const int NoteMaxLength = 500;

    /// <summary>
    /// Why a day as sent cannot be kept, or null where it can. The one set of
    /// rules a day's own figures answer to, whichever way the day comes in:
    /// saved from the day panel, or carried in from somebody's spreadsheet.
    /// </summary>
    public static DayRefusal? Refusal(DaySaveDto request)
    {
        if (request.note?.Length > NoteMaxLength)
            return new($"Note must be at most {NoteMaxLength} characters.", ErrorCodes.DayNoteLong);

        if (new[] { request.tips, request.tips_cash, request.tip_pool, request.deductions }
                .Concat((request.shifts ?? []).Select(entry => entry.revenue))
                .Any(MoneyLimits.Exceeds))
            return new(MoneyLimits.TooLarge, ErrorCodes.MoneyTooLarge);

        request = Rounded(request);

        if (request.tips < 0 || request.tips_cash < 0)
            return new("Tips cannot be negative.", ErrorCodes.DayTipsNegative);

        if (request.tips_cash > (request.tips ?? 0m))
            return new("Cash tips cannot exceed the total.", ErrorCodes.DayCashTips);

        if (request.deductions < 0)
            return new("Deductions cannot be negative.", ErrorCodes.DayDeductionsNegative);

        return null;
    }

    /// <summary>
    /// Money is kept to the kopeck, by the same rule it is reported by. A
    /// figure typed by hand never has more; a longer one is a client's
    /// floating-point tail, and stored as it came it would add fractions of a
    /// kopeck to every total the day is part of.
    /// </summary>
    public static DaySaveDto Rounded(DaySaveDto request) => request with
    {
        tips = Kopecks.Round(request.tips),
        tips_cash = Kopecks.Round(request.tips_cash),
        tip_pool = Kopecks.Round(request.tip_pool),
        deductions = Kopecks.Round(request.deductions),
    };
}

/// <summary>Why a day cannot be kept: the words, and the code a client says them by.</summary>
public sealed record DayRefusal(string Message, string Code);
