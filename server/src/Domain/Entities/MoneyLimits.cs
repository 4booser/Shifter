namespace Shifter.Domain.Entities;

/// <summary>The largest single amount any money field takes: tips, takings, a fine, a payment, a rate.</summary>
// More than any evening's tips or any one payment; past it a typed figure is a
// slip of the finger or a till sending garbage, and far past it the arithmetic
// overflows. One bound for every field, so a figure refused on the day panel is
// not quietly taken by a webhook, a payment or a shift's rate, where it would
// swell every month, year and forecast it is part of. The clients check the
// same number before sending, and the message is fixed text so they can say it
// in their own language.
public static class MoneyLimits
{
    public const decimal Amount = 100_000_000m;

    public const string TooLarge = "An amount must be at most 100 000 000.";

    public static bool Exceeds(decimal? amount) => amount > Amount;
}
