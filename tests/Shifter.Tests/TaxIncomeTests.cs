using Shifter.Application.Features.Papers;
using Shifter.Application.Features.Tax;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;

using Xunit;

namespace Shifter.Tests;

/// <summary>A year's income is counted in one currency, each payment at the rate of the day it arrived.</summary>
public class TaxIncomeTests
{
    private static Payout Paid(decimal amount, string currency, string on, decimal? rate = null) => new()
    {
        UserId = Build.UserId,
        Amount = amount,
        Currency = currency,
        ReceivedOn = DateOnly.Parse(on),
        PeriodFrom = DateOnly.Parse(on).AddDays(-30),
        PeriodTo = DateOnly.Parse(on),
        RateToBase = rate,
        RateOn = rate is null ? null : DateOnly.Parse(on),
    };

    private static TaxIncome.Rates On(string day, params (string Code, decimal Rate)[] rates)
    {
        var date = DateOnly.Parse(day);

        return new TaxIncome.Rates
        {
            [date] = rates.ToDictionary(rate => rate.Code, rate => (rate.Rate, date)),
        };
    }

    [Fact]
    public void Zlotys_and_tenge_are_counted_in_hryvnia_at_the_rate_of_the_day_each_arrived()
    {
        // 240 zł arrived with the day's rate written on it; 16 000 ₸ arrived
        // with none, and the bank's rate for that day is looked up.
        TaxIncome.Rates rates = On("2026-11-25", ("KZT", 0.0812m));

        var income = TaxIncome.Paid(
            [Paid(240m, "PLN", "2026-11-20", rate: 11.0479m), Paid(16_000m, "KZT", "2026-11-25")],
            "UAH",
            rates);

        // 2 651.50 + 1 299.20, not 16 240.
        Assert.Equal(3_950.70m, income.Amount);
        Assert.Equal("UAH", income.Currency);
        Assert.Equal(["KZT", "PLN"], income.Currencies);
        Assert.Empty(income.Unconverted);
    }

    [Fact]
    public void A_payment_from_a_place_with_no_currency_is_hryvnia_and_one_with_no_place_is_the_currency_asked_for()
    {
        // Counted in złoty: the place with no currency set earns hryvnia, and
        // its payment is the same hryvnia, converted on the day it arrived.
        var fromPlace = Paid(1_100m, "", "2026-11-20");
        fromPlace.LocationId = 7;
        var loose = Paid(50m, "", "2026-11-20");

        Assert.Equal("UAH", TaxIncome.CurrencyOf(fromPlace, "PLN"));
        Assert.Equal("PLN", TaxIncome.CurrencyOf(loose, "PLN"));

        var income = TaxIncome.Paid([fromPlace, loose], "PLN", On("2026-11-20", ("PLN", 11m)));

        Assert.Equal(150m, income.Amount);
        Assert.Equal(["PLN", "UAH"], income.Currencies);
    }

    [Fact]
    public void A_payment_with_no_rate_is_named_rather_than_added_as_the_currency_asked_for()
    {
        var income = TaxIncome.Paid(
            [Paid(240m, "PLN", "2026-11-20", rate: 11.0479m), Paid(16_000m, "KZT", "2026-11-25"), Paid(1_000m, "UAH", "2026-11-26")],
            "UAH",
            new TaxIncome.Rates());

        Assert.Equal(3_651.50m, income.Amount);
        Assert.Equal(["KZT"], income.Unconverted);
        Assert.Equal(["KZT", "PLN", "UAH"], income.Currencies);
    }

    [Fact]
    public void The_rate_recorded_on_a_payment_is_the_one_it_is_counted_at_not_todays()
    {
        // The bank says 12 on the day of asking; the payment was recorded at 11.
        var income = TaxIncome.Paid(
            [Paid(100m, "PLN", "2026-03-02", rate: 11m)],
            "UAH",
            On("2026-03-02", ("PLN", 12m)));

        Assert.Equal(1_100m, income.Amount);
    }

    [Fact]
    public void Counted_in_zlotys_the_hryvnia_and_the_tenge_go_through_the_rates_of_their_own_days()
    {
        // A Polish profile: hryvnia at 10 to the złoty on the day they
        // arrived, euros through their own recorded rate and the złoty's rate
        // that day, and a payment with no place on it in the currency asked
        // for.
        TaxIncome.Rates rates = new()
        {
            [new DateOnly(2026, 5, 4)] = new Dictionary<string, (decimal, DateOnly)> { ["PLN"] = (10m, new DateOnly(2026, 5, 4)) },
            [new DateOnly(2026, 6, 1)] = new Dictionary<string, (decimal, DateOnly)> { ["PLN"] = (11m, new DateOnly(2026, 6, 1)) },
        };

        var income = TaxIncome.Paid(
            [Paid(1_000m, "UAH", "2026-05-04"), Paid(500m, "PLN", "2026-05-20"), Paid(300m, "", "2026-05-21"), Paid(2_200m, "EUR", "2026-06-01", rate: 44m)],
            "PLN",
            rates);

        // 100 + 500 + 300 + 2 200 × 44 / 11.
        Assert.Equal(9_700m, income.Amount);
        Assert.Empty(income.Unconverted);
    }

    [Fact]
    public void Earnings_are_converted_a_month_at_a_time_at_the_rate_of_the_months_last_day()
    {
        EarnedByCurrency.Line[] lines =
        [
            new("2026-01", "UAH", 10, 80, 20_000m, 0m),
            new("2026-01", "EUR", 4, 30, 500m, 20m),
            new("2026-02", "EUR", 4, 30, 400m, 0m),
            new("2026-03", "KZT", 2, 16, 16_000m, 0m),
        ];

        TaxIncome.Rates rates = new()
        {
            [new DateOnly(2026, 1, 31)] = new Dictionary<string, (decimal, DateOnly)> { ["EUR"] = (45m, new DateOnly(2026, 1, 30)) },
            // February is still running: today's rate.
            [new DateOnly(2026, 2, 20)] = new Dictionary<string, (decimal, DateOnly)> { ["EUR"] = (46m, new DateOnly(2026, 2, 20)) },
        };

        var income = TaxIncome.Earned(lines, "UAH", new DateOnly(2026, 2, 20), rates);

        Assert.Equal(20_000m + 22_500m + 18_400m, income.Amount);
        Assert.Equal(["EUR", "KZT", "UAH"], income.Currencies);
        Assert.Equal(["KZT"], income.Unconverted);
    }
}
