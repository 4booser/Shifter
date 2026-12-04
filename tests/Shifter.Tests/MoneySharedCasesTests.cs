using System.Text.Json;

using Shifter.Application.Common.Text;

using Xunit;

namespace Shifter.Tests;

/// <summary>How a sum is written, against shared/money/money.cases.json: the cases the web and the phone run too, so a figure the server put into a sentence reads like the same figure drawn beside it.</summary>
public class MoneySharedCasesTests
{
    private const string Fixture = "shared/money/money.cases.json";

    private static readonly Lazy<JsonElement> Cases = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), Fixture))).RootElement.Clone());

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return directory!.FullName;
    }

    public static IEnumerable<object[]> Names()
        => Cases.Value.GetProperty("cases").EnumerateArray()
            .Select(entry => new object[] { entry.GetProperty("name").GetString()! });

    [Theory]
    [MemberData(nameof(Names))]
    public void The_shared_cases_hold(string name)
    {
        JsonElement entry = Cases.Value.GetProperty("cases").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == name);

        MoneyStyle style = MoneyStyle.Default;

        if (entry.TryGetProperty("style", out JsonElement patch))
        {
            style = style with
            {
                Mark = patch.TryGetProperty("mark", out var mark) ? mark.GetString()! : style.Mark,
                Before = patch.TryGetProperty("before", out var before) ? before.GetBoolean() : style.Before,
                Decimals = patch.TryGetProperty("decimals", out var decimals) ? decimals.GetInt32() : style.Decimals,
                Group = patch.TryGetProperty("group", out var group) ? group.GetBoolean() : style.Group,
                Language = patch.TryGetProperty("language", out var language) ? language.GetString()! : style.Language,
            };
        }

        if (entry.TryGetProperty("base", out JsonElement code)) style = style with { Base = code.GetString()! };

        decimal value = entry.GetProperty("value").GetDecimal();
        string expected = entry.GetProperty("text").GetString()!;

        Assert.Equal(
            expected,
            entry.TryGetProperty("currency", out JsonElement currency)
                ? Figures.Money(value, currency.GetString(), style)
                : Figures.Money(value, style));
    }

    [Fact]
    public void The_default_is_the_page_s_default()
        => Assert.Equal("₴842,80", Figures.Money(842.8m));

    [Fact]
    public void Sums_in_several_currencies_are_never_added()
        => Assert.Equal(
            "₴12\u00a0000 + 16\u00a0000 KZT + 240 PLN",
            Figures.Sums(
                [new("PLN", 200m), new("KZT", 16_000m), new("", 7_000m), new("UAH", 5_000m), new("PLN", 40m)],
                MoneyStyle.Default));

    [Fact]
    public void A_style_read_from_a_page_keeps_what_it_can_read()
    {
        Assert.Equal(new MoneyStyle("zł", false, 0, true, "uk", "PLN"), MoneyStyle.Read("zł", false, 0, null, "pln", "uk"));
        Assert.Equal(MoneyStyle.Default, MoneyStyle.Read(null, null, 3, null, "złoty", "de"));
    }
}
