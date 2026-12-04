using Shifter.Application.Features.Assistant;

using Xunit;

namespace Shifter.Tests;

/// <summary>
/// The model words an answer without learning where somebody works: a place
/// goes to it under a stand-in, and the real name is put back before anybody
/// reads the answer.
/// </summary>
public class PlaceAliasesTests
{
    private static AssistantFacts Facts(params string[] places)
        => new(
            "2026-11-01", "2026-11-30", "месяц",
            42_000m, 0m, 42_000m, 0m, 12, 96, 437.5m,
            38_000m, 0m, 0m, 4_000m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0,
            5_200m, "2026-11-14", "Friday", "Saturday", 900m, 12m, 18,
            places.Select(name => new AssistantPlace(name, 48, 21_000m, "UAH")).ToArray(),
            39_000m, ["UAH"]);

    [Fact]
    public void EveryPlaceGoesOutUnderAStandIn()
    {
        var facts = Facts("Ресторан «Сад»", "Кофейня на Подоле");

        var told = PlaceAliases.For(facts).Hide(facts);

        Assert.Equal(["МЕСТО_1", "МЕСТО_2"], told.Places.Select(place => place.Name));

        // Only the name changed: the hours and the money are the facts.
        Assert.Equal(facts.Places.Select(place => place.Earned), told.Places.Select(place => place.Earned));
        Assert.Equal(facts.Earned, told.Earned);
    }

    [Fact]
    public void TheBucketForShiftsWithNoPlaceIsOursAndGoesAsItIs()
    {
        var facts = Facts(PlaceAliases.NoPlace, "Ресторан «Сад»");

        var told = PlaceAliases.For(facts).Hide(facts);

        Assert.Equal([PlaceAliases.NoPlace, "МЕСТО_1"], told.Places.Select(place => place.Name));
    }

    [Fact]
    public void TheRealNamesAreBackBeforeAnybodyReadsTheAnswer()
    {
        var aliases = PlaceAliases.For(Facts("Ресторан «Сад»", "Кофейня на Подоле"));

        Assert.Equal(
            "Больше всего принёс Ресторан «Сад»: 21 000 ₴. Кофейня на Подоле — столько же.",
            aliases.Restore("Больше всего принёс МЕСТО_1: 21 000 ₴. МЕСТО_2 — столько же."));
    }

    [Fact]
    public void TheTenthPlaceIsNotTheFirstWithAZeroAfterIt()
    {
        var aliases = PlaceAliases.For(Facts(Enumerable.Range(1, 12).Select(index => $"Зал {index}").ToArray()));

        Assert.Equal("Зал 10 и Зал 1.", aliases.Restore("МЕСТО_10 и МЕСТО_1."));
    }

    [Theory]
    [InlineData("В МЕСТЕ_1 вышло больше.")]
    [InlineData("Больше всего в месте_1.")]
    [InlineData("Лучшее — МЕСТО_ 1.")]
    [InlineData("Лучшее — МЕСТО_7.")]
    [InlineData("Лучшее — МЕСТО_0.")]
    [InlineData("Лучшее — МЕСТО 1.")]
    [InlineData("Лучшее — МЕСТО1.")]
    public void AnAnswerWithAStandInThatCannotBeTracedIsNotShown(string answer)
    {
        // Bent into another case, taken apart, or numbered past the list: the
        // caller gets nothing and falls back to its own words.
        Assert.Null(PlaceAliases.For(Facts("Ресторан «Сад»", "Кофейня на Подоле")).Restore(answer));
    }

    [Fact]
    public void APlaceThatIsItselfCalledLikeAStandInComesBackWhole()
    {
        var aliases = PlaceAliases.For(Facts("место_силы"));

        Assert.Equal("Всё заработано в место_силы.", aliases.Restore("Всё заработано в МЕСТО_1."));
    }

    [Fact]
    public void AnAnswerThatNamesNoPlaceIsLeftAlone()
    {
        var aliases = PlaceAliases.For(Facts("Ресторан «Сад»"));

        Assert.Equal("За месяц 42 000 ₴.", aliases.Restore("За месяц 42 000 ₴."));
        Assert.Equal("На месте 2 часа.", aliases.Restore("На месте 2 часа."));
        Assert.Null(aliases.Restore(null));
    }
}
