namespace Shifter.Domain.Entities;

/// <summary>How many photos one account has had read on one day. Every reading is paid for, so the count lives where a restart or a second process cannot start it again from nothing.</summary>
public sealed class PhotoReading
{
    public int UserId { get; set; }

    /// <summary>The day in UTC, the one the daily limit counts in.</summary>
    public DateOnly Day { get; set; }

    public int Count { get; set; }
}
