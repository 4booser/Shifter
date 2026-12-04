using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>Money is rounded to the kopeck one way: half a kopeck goes up, away from zero, as a payroll rounds it.</summary>
public class KopecksTests
{
    // Each of these lands exactly on half a kopeck with an even digit before
    // it, which is where rounding half to even and half away from zero part.
    // 0.015 would not do: both ways give 0.02.
    [Theory]
    [InlineData("125.125", "125.13")] // a pool of 1 001 at 12.5%
    [InlineData("752.625", "752.63")] // 7.5 h at 100.35
    [InlineData("61.725", "61.73")] // 5% of 1 234.50
    [InlineData("0.025", "0.03")]
    [InlineData("-0.005", "-0.01")]
    [InlineData("-125.125", "-125.13")]
    [InlineData("1967.00000000000070", "1967.00")]
    [InlineData("19.994", "19.99")]
    public void Half_a_kopeck_goes_away_from_zero(string amount, string rounded)
    {
        Assert.Equal(
            decimal.Parse(rounded, System.Globalization.CultureInfo.InvariantCulture),
            Kopecks.Round(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Nothing_stays_nothing()
    {
        Assert.Null(Kopecks.Round((decimal?)null));
        Assert.Equal(0.03m, Kopecks.Round((decimal?)0.025m));
    }

    [Fact]
    public void The_tax_estimate_rounds_by_the_same_rule()
    {
        var profile = new TaxProfile { UserId = 1, Name = "ФОП", Year = 2026, Percent = 5m };

        var reading = TaxYear.Read(profile, 1_234.50m, new DateOnly(2026, 6, 15));

        Assert.Equal(61.73m, reading.OnIncome);

        // An income added up from unrounded shifts is reported, and taxed, to the kopeck.
        Assert.Equal(270_438.50m, TaxYear.Read(profile, 270_438.50000000000140m, new DateOnly(2026, 6, 15)).Income);
    }

    [Fact]
    public void The_tip_jar_rounds_by_the_same_rule()
    {
        var state = TipJar.Since(12.5m, 0m, 1_001m, new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 1));

        Assert.Equal(125.13m, state.Saved);
    }

    [Fact]
    public void An_hour_rate_is_priced_from_the_minutes_without_a_tail()
    {
        // 18:00 to 03:52 with half an hour off: nine hours and twenty two
        // minutes at 210, which by way of a double came to 1 967.00000000000070.
        var template = Build.Template(1, amount: 210m, start: "18:00", end: "03:52");

        template.Breaks = [new Break { Duration = TimeSpan.FromMinutes(30) }];

        var entry = DayShift.From(template, worked: true);

        Assert.Equal(1_967m, entry.BasePay);
        Assert.Equal("1967", entry.BasePay.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // ==== Sharing an amount out ====

    [Fact]
    public void Two_kopecks_in_four_equal_parts_are_two_kopecks_and_two_nothings()
    {
        var shares = Kopecks.Apportion(0.02m, new Dictionary<int, decimal>
        {
            [1] = 0.005m,
            [2] = 0.005m,
            [3] = 0.005m,
            [4] = 0.005m,
        });

        // Rounded one by one, the first three were a kopeck each and the last
        // was handed minus one to make the sum come out.
        Assert.Equal([0.01m, 0.01m, 0m, 0m], shares.Values);
        Assert.Equal(0.02m, shares.Values.Sum());
    }

    [Fact]
    public void A_negative_amount_is_shared_as_the_mirror_of_its_positive()
    {
        var shares = Kopecks.Apportion(-0.02m, new Dictionary<int, decimal>
        {
            [1] = -0.005m,
            [2] = -0.005m,
            [3] = -0.005m,
            [4] = -0.005m,
        });

        Assert.Equal([-0.01m, -0.01m, 0m, 0m], shares.Values);
    }

    [Fact]
    public void The_odd_kopeck_goes_to_the_part_that_lost_most_to_the_cut()
    {
        // Cut to whole kopecks the three are 9.99 between them. The kopeck left
        // over goes to the middle one, which lost 0.7 of a kopeck to the cut,
        // rather than to whichever comes first or last.
        var shares = Kopecks.Apportion(10m, new Dictionary<string, decimal>
        {
            ["a"] = 3.331m,
            ["b"] = 3.337m,
            ["c"] = 3.332m,
        });

        Assert.Equal(3.33m, shares["a"]);
        Assert.Equal(3.34m, shares["b"]);
        Assert.Equal(3.33m, shares["c"]);
    }

    [Fact]
    public void Without_an_amount_the_parts_add_up_to_their_own_sum_rounded()
    {
        // Two places on half a kopeck each: the day says 0.01, so the places do.
        var shares = Kopecks.Apportion(new Dictionary<int, decimal> { [1] = 0.005m, [2] = 0.005m });

        Assert.Equal(0.01m, shares.Values.Sum());
        Assert.All(shares.Values, share => Assert.True(share >= 0m));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void Shares_add_up_exactly_and_none_strays_a_kopeck_from_its_part(int places)
    {
        var random = new Random(places);

        for (int round = 0; round < 500; round++)
        {
            decimal amount = random.Next(-100_000, 100_000) / 100m;
            double[] weights = [.. Enumerable.Range(0, places).Select(_ => random.NextDouble() + 0.01)];
            double total = weights.Sum();
            var parts = Enumerable.Range(0, places)
                .ToDictionary(index => index, index => amount * (decimal)(weights[index] / total));

            var shares = Kopecks.Apportion(amount, parts);

            Assert.Equal(amount, shares.Values.Sum());

            foreach (var (key, share) in shares)
            {
                Assert.Equal(share, Math.Round(share, 2));
                Assert.True(Math.Abs(share - parts[key]) < 0.01m, $"{share} for {parts[key]} of {amount}");
                Assert.True(amount >= 0m ? share >= 0m : share <= 0m, $"{share} of {amount}");
            }
        }
    }
}
