using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;

using Xunit;

namespace Shifter.Tests;

/// <summary>Fines split by what caused them.</summary>
public class DeductionReasonTests
{
    private static Day Cost(string date, decimal amount, string? reason)
        => new Day
        {
            UserId = Build.UserId,
            Date = DateOnly.Parse(date),
            Deductions = amount,
            DeductionReason = reason,
        };

    [Fact]
    public void FinesAreGroupedByCauseLargestFirst()
    {
        FineByReason[] split = DeductionRule.ByReason([
            Cost("2026-03-01", 100m, "breakage"),
            Cost("2026-03-04", 900m, "shortfall"),
            Cost("2026-03-09", 200m, "breakage"),
        ]);

        Assert.Equal(2, split.Length);
        Assert.Equal("shortfall", split[0].Reason);
        Assert.Equal(900m, split[0].Amount);
        Assert.Equal(1, split[0].Days);
        Assert.Equal("breakage", split[1].Reason);
        Assert.Equal(300m, split[1].Amount);
        Assert.Equal(2, split[1].Days);
    }

    [Fact]
    public void ADayThatCostNothingIsNotAFine()
    {
        // Zero is an answer to "how much", not a fine worth naming.
        Assert.Empty(DeductionRule.ByReason([Cost("2026-03-01", 0m, null)]));
    }

    [Fact]
    public void AFineWithNoReasonGivenIsStillCounted()
    {
        // Everything recorded before the reason existed lands here, and so does
        // everyone who could not be bothered. Dropping it would make the split
        // add up to less than the total on the same page.
        FineByReason[] split = DeductionRule.ByReason([Cost("2026-03-01", 250m, null)]);

        Assert.Equal("unsaid", Assert.Single(split).Reason);
        Assert.Equal(250m, split[0].Amount);
    }
}
