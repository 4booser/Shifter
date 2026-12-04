using System.Text.Json;

using Shifter.Application.Features.Telegram;

using Xunit;

namespace Shifter.Tests;

public class TelegramCommandsTests
{
    [Theory]
    [InlineData("сегодня", TelegramCommand.Today)]
    [InlineData("/today", TelegramCommand.Today)]
    [InlineData("Завтра", TelegramCommand.Tomorrow)]
    [InlineData("місяць", TelegramCommand.Month)]
    [InlineData("Неделя", TelegramCommand.Week)]
    [InlineData("тиждень", TelegramCommand.Week)]
    [InlineData("/week", TelegramCommand.Week)]
    [InlineData("начал", TelegramCommand.ClockIn)]
    [InlineData("закончила", TelegramCommand.ClockOut)]
    [InlineData("/help", TelegramCommand.Help)]
    [InlineData("что-то левое", TelegramCommand.None)]
    public void ReadsThePhrasebook(string text, TelegramCommand expected)
        => Assert.Equal(expected, TelegramCommands.Parse(text).Command);

    [Fact]
    public void AFinishPastMidnightIsFiledOnTheDayTheShiftStarted()
    {
        TimeZoneInfo kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

        // Sunday 13:02 in Kyiv, however late on Monday «закончил» arrives.
        DateTime started = new(2026, 11, 8, 11, 2, 0, DateTimeKind.Utc);

        Assert.Equal(new DateOnly(2026, 11, 8), TelegramBotService.ClockInDate(started, kyiv));

        // 00:30 on Monday in Kyiv is still Sunday in UTC, and the person's day is the one that counts.
        Assert.Equal(
            new DateOnly(2026, 11, 9),
            TelegramBotService.ClockInDate(new DateTime(2026, 11, 8, 22, 30, 0, DateTimeKind.Utc), kyiv));
    }

    /// <summary>The shape the codes had before; one arriving now is a code that has run out, not chatter.</summary>
    [Fact]
    public void ASixDigitNumberIsALinkCode()
    {
        var (command, argument) = TelegramCommands.Parse("482913");

        Assert.Equal(TelegramCommand.Link, command);
        Assert.Equal("482913", argument);
    }

    [Fact]
    public void StartCarriesItsPayload()
    {
        var (command, argument) = TelegramCommands.Parse("/start 482913");

        Assert.Equal(TelegramCommand.Link, command);
        Assert.Equal("482913", argument);
    }

    [Theory]
    [InlineData("/tz Europe/Warsaw")]
    [InlineData("tz Europe/Warsaw")]
    [InlineData("часовой пояс Europe/Warsaw")]
    [InlineData("Часовой пояс   Europe/Warsaw ")]
    [InlineData("часовий пояс Europe/Warsaw")]
    public void TimeZoneKeepsTheArgumentCase(string text)
    {
        var (command, argument) = TelegramCommands.Parse(text);

        Assert.Equal(TelegramCommand.TimeZone, command);
        Assert.Equal("Europe/Warsaw", argument);
    }

    [Theory]
    [InlineData("начал вечер", "вечер")]
    [InlineData("Начала Утро", "Утро")]
    [InlineData("почав  нічна зміна", "нічна зміна")]
    [InlineData("начал", "")]
    [InlineData("start", "")]
    public void A_start_carries_the_shift_it_names(string text, string shift)
    {
        var (command, argument) = TelegramCommands.Parse(text);

        Assert.Equal(TelegramCommand.ClockIn, command);
        Assert.Equal(shift, argument);
    }

    [Theory]
    [InlineData("K7QM-4XPR", "K7QM4XPR")]
    [InlineData("k7qm4xpr", "K7QM4XPR")]
    [InlineData("/K7QM 4XPR", "K7QM4XPR")]
    public void An_eight_character_code_is_read_however_it_was_typed(string text, string code)
        => Assert.Equal((TelegramCommand.Link, code), TelegramCommands.Parse(text));

    [Theory]
    // Eight letters with no digit are a word, which is never a code.
    [InlineData("tomorrow")]
    [InlineData("schedule")]
    // A letter the codes leave out.
    [InlineData("K7QM4XP0")]
    [InlineData("K7QM4XP")]
    public void Something_that_is_not_shaped_like_a_code_is_not_one(string text)
        => Assert.NotEqual(TelegramCommand.Link, TelegramCommands.Parse(text).Command);

    [Fact]
    public void Tomorrow_is_still_tomorrow()
        => Assert.Equal(TelegramCommand.Tomorrow, TelegramCommands.Parse("tomorrow").Command);

    [Fact]
    public void Every_list_of_commands_names_the_week_and_the_pay()
    {
        Assert.Contains("неделя", TelegramCommands.Line);
        Assert.Contains("зарплата", TelegramCommands.Line);

        // Each word in the list is one the bot understands.
        foreach (var word in TelegramCommands.Line.Split(" · ").Where(word => !word.StartsWith('/')))
            Assert.NotEqual(TelegramCommand.None, TelegramCommands.Parse(word).Command);
    }

    /// <summary>The hint on the account page names the same commands the bot lists.</summary>
    [Fact]
    public void The_account_page_names_the_commands_the_bot_lists()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        var page = File.ReadAllText(Path.Combine(directory.FullName, "web", "src", "app", "account", "page.tsx"));
        var hint = System.Text.RegularExpressions.Regex.Match(page, "t\\('(«сегодня»[^']*)'\\)").Groups[1].Value;

        Assert.NotEqual("", hint);

        foreach (var word in TelegramCommands.Line.Split(" · "))
            Assert.Contains($"«{word}»", hint);
    }

    [Theory]
    [InlineData(1, "смена")]
    [InlineData(2, "смены")]
    [InlineData(5, "смен")]
    [InlineData(11, "смен")]
    [InlineData(14, "смен")]
    [InlineData(21, "смена")]
    [InlineData(102, "смены")]
    [InlineData(111, "смен")]
    public void Bends_the_counted_word(int count, string expected)
        => Assert.Equal(expected, TelegramCommands.Plural(count, "смена", "смены", "смен"));

    [Theory]
    [InlineData("зарплата")]
    [InlineData("Зарплата")]
    [InlineData("/pay")]
    [InlineData("гроші")]
    [InlineData("выплата")]
    public void The_money_question_lands_on_the_pay_command(string text)
        => Assert.Equal(TelegramCommand.Pay, TelegramCommands.Parse(text).Command);

    [Fact]
    public void A_word_containing_money_keeps_its_own_command()
        => Assert.Equal(TelegramCommand.Today, TelegramCommands.Parse("сегодня").Command);

    private static JsonElement Update(string chat)
        => JsonDocument.Parse(
            """{"update_id": 7, "message": {"message_id": 1, "chat": """ + chat + """, "text": "месяц"}}""")
            .RootElement;

    [Theory]
    [InlineData("""{"id": -1001234567890, "type": "supergroup", "title": "Бар"}""")]
    [InlineData("""{"id": -123456789, "type": "group", "title": "Бар"}""")]
    [InlineData("""{"id": -1001234567890, "type": "channel", "title": "Бар"}""")]
    [InlineData("""{"id": 123456789}""")]
    public void A_message_from_a_chat_that_is_not_one_persons_own_goes_no_further(string chat)
        => Assert.Null(TelegramUpdates.Read(Update(chat)));

    [Fact]
    public void A_message_in_a_private_chat_is_read_with_its_chat_and_text()
        => Assert.Equal(
            new TelegramMessage(123456789, "месяц", "Оля"),
            TelegramUpdates.Read(Update("""{"id": 123456789, "type": "private", "first_name": "Оля"}""")));

    [Fact]
    public void A_chat_is_named_by_its_username_where_it_has_one()
    {
        Assert.Equal(
            "@olya_bar",
            TelegramUpdates.Read(Update(
                """{"id": 5, "type": "private", "first_name": "Оля", "last_name": "К", "username": "olya_bar"}"""))!.Name);

        Assert.Equal(
            "Оля К",
            TelegramUpdates.Read(Update("""{"id": 5, "type": "private", "first_name": "Оля", "last_name": "К"}"""))!.Name);

        Assert.Null(TelegramUpdates.Read(Update("""{"id": 5, "type": "private"}"""))!.Name);

        // A name dressed up as a username is shown as the name it is.
        Assert.Equal(
            "olya_bar",
            TelegramUpdates.Read(Update("""{"id": 5, "type": "private", "first_name": "@olya_bar"}"""))!.Name);
    }

    [Fact]
    public void An_update_without_a_text_message_is_skipped()
    {
        Assert.Null(TelegramUpdates.Read(JsonDocument.Parse("""{"update_id": 8, "edited_message": {}}""").RootElement));
        Assert.Null(TelegramUpdates.Read(JsonDocument.Parse(
            """{"update_id": 9, "message": {"chat": {"id": 5, "type": "private"}, "sticker": {}}}""").RootElement));
    }
}
