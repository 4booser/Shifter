using Shifter.Application.Features.Assistant;

using Xunit;

namespace Shifter.Tests;

/// <summary>The model's words are shown only where every number in them is one it was given.</summary>
public class ModelNumbersTests
{
    private const string Facts = """{"From":"2026-11-01","To":"2026-11-30","Earned":12345.67,"Hours":37.483333333333334,"Shifts":4,"PerHour":329.37,"BestDayDate":"2026-11-20","Places":[{"Name":"Бар 24","Earned":8000.0}]}""";

    [Theory]
    [InlineData("За месяц вышло 12 345,67 ₴ за 4 смены.")]
    // A sum rounded the way people say it.
    [InlineData("За месяц вышло 12 346 ₴, это примерно 329 ₴ в час.")]
    [InlineData("Около 37,5 часа работы.")]
    // Spaces of every width a formatter puts between thousands.
    [InlineData("Вышло 12 345,67 ₴ и 12 346 ₴.")]
    // Dates, in words and in figures.
    [InlineData("Лучший день — 20 ноября, 20.11.2026; 8 000 ₴ принёс Бар 24.")]
    [InlineData("Чисел здесь нет вовсе.")]
    public void Numbers_the_facts_hold_pass(string said)
        => Assert.True(ModelNumbers.Agree(said, Facts));

    [Theory]
    [InlineData("За месяц вышло 12 845 ₴.")]
    [InlineData("Вы отработали 5 смен.")]
    [InlineData("Около 12,3 тыс. ₴.")]
    [InlineData("В час выходило 330 ₴.")]
    [InlineData("Лучший день — 21.11.")]
    public void A_number_the_facts_do_not_hold_does_not(string said)
        => Assert.False(ModelNumbers.Agree(said, Facts));

    [Fact]
    public void Our_own_text_and_the_question_count_as_sources()
    {
        Assert.True(ModelNumbers.Agree("За 3 месяца на 15% больше.", Facts, "На 15% больше, чем в прошлый раз.", "что за 3 месяца?"));
    }

    [Fact]
    public void Numbers_are_read_whole()
    {
        Assert.Equal(
            [20m, 11m, 2026m, 12345.67m, 37.5m, 4m],
            ModelNumbers.In("20.11.2026: 12 345,67 ₴, 37.5 ч, 4 смены"));
    }
}
