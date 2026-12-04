using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.business.DTOs;

/// <summary>How the money of a range of days is written, whatever currencies its places are paid in.</summary>
// README: different currencies are never added. A range whose places all pay
// in one currency has one total, written in it; a range paid in two has none,
// and each currency is summed over its own places instead. The brief, the bot
// and the weekly push all read a range through this.
public static class RangeMoney
{
    /// <summary>The purse every sum of the range is written in, or null where its places pay in more than one currency.</summary>
    public static Purse? PurseOf(DaysDto range, MoneyStyle style)
        => Purse.For(style, range.by_location.Select(place => place.currency).Concat(range.currencies));

    /// <summary>What the range earned: one sum in its one currency, else a sum per currency over the places.</summary>
    public static string Earned(DaysDto range, MoneyStyle style)
        => PurseOf(range, style) is { } purse
            ? purse.Of(range.total_earned)
            : Figures.Sums(range.by_location.Select(place => new CurrencyAmount(place.currency, place.earned)), style);
}
