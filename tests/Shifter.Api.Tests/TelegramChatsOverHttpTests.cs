using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Telegram;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The bot talks to one person in their own chat with it, and to nobody in a chat that is shared.</summary>
[Collection("api")]
public sealed class TelegramChatsOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TelegramBotService Bot => api.Services.GetRequiredService<TelegramBotService>();

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private Task<int> UserIdAsync(string login)
        => WithDbAsync(db => db.Users
            .Where(user => user.Login == login)
            .Select(user => user.Id)
            .SingleAsync(Ct));

    private Task<TelegramLink[]> LinksAsync(int user)
        => WithDbAsync(db => db.TelegramLinks
            .AsNoTracking()
            .Where(link => link.UserId == user)
            .ToArrayAsync(Ct));

    // Telegram numbers a chat with one person above zero and every group
    // below it; a supergroup's number starts with -100.
    private static long Private(int user) => 7_300_000_000L + user;

    private static long Group(int user) => -1_007_300_000_000L - user;

    [Fact]
    public async Task A_code_sent_to_a_group_binds_nothing_and_still_works_in_the_private_chat()
    {
        var (_, login) = await api.SignInAsync("tggroup");
        var user = await UserIdAsync(login);
        string code;

        using (var scope = api.Services.CreateScope())
            code = (await scope.ServiceProvider.GetRequiredService<TelegramLinkCodes>().IssueAsync(user, null, Ct)).Code;

        var refused = await Bot.HandleAsync(Group(user), code, Ct);

        Assert.NotNull(refused);
        Assert.Contains("только в личных сообщениях", refused);
        Assert.Empty(await LinksAsync(user));

        // The code was not spent on the refusal: it is still the person's to
        // use where it was meant for.
        var bound = await Bot.HandleAsync(Private(user), code, Ct);

        Assert.StartsWith("Готово", bound);
        Assert.Equal(Private(user), Assert.Single(await LinksAsync(user)).ChatId);
    }

    [Fact]
    public async Task A_group_bound_to_an_account_is_told_nothing_about_it_and_writes_nothing_to_it()
    {
        var (client, login) = await api.SignInAsync("tgbound");
        var user = await UserIdAsync(login);

        // A worked shift today, so there is a month's money to ask about and
        // exactly one template for «закончил» to file a shift under.
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, kyiv).DateTime);

        var shift = await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "11:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
            auto_clock = false,
        });

        shift.EnsureSuccessStatusCode();

        (await client.PutAsJsonAsync($"/shifter/v1/days/{today:yyyy-MM-dd}", new
        {
            shifts = new[]
            {
                new
                {
                    shift_id = (await shift.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetInt32(),
                    worked = true,
                    needs_cover = false,
                    actual_start = (string?)null,
                    actual_end = (string?)null,
                    break_minutes = (int?)null,
                    revenue = (decimal?)null,
                },
            },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        })).EnsureSuccessStatusCode();

        // The binding as it could be made before the bot told chats apart.
        await WithDbAsync(async db =>
        {
            db.TelegramLinks.Add(new TelegramLink { UserId = user, ChatId = Group(user), TimeZone = "Europe/Kyiv" });

            return await db.SaveChangesAsync(Ct);
        });

        List<string?> replies = [];

        foreach (var text in new[] { "месяц", "зарплата", "сегодня", "неделя", "начал", "закончил", "/tz Europe/Warsaw" })
            replies.Add(await Bot.HandleAsync(Group(user), text, Ct));

        // One answer whatever was asked, and no figure in it: not the money,
        // not a date, not the hours of a shift.
        var reply = Assert.Single(replies.Distinct());

        Assert.NotNull(reply);
        Assert.Contains("только в личных сообщениях", reply);
        Assert.DoesNotContain(reply, char.IsDigit);

        // And nothing was written on the account's behalf.
        var link = Assert.Single(await LinksAsync(user));

        Assert.Null(link.ClockInAtUtc);
        Assert.Equal("Europe/Kyiv", link.TimeZone);

        // The same account from its own chat is answered as before.
        await WithDbAsync(db => db.TelegramLinks
            .Where(row => row.UserId == user)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ChatId, Private(user)), Ct));

        Assert.Contains("1 100", (await Bot.HandleAsync(Private(user), "месяц", Ct))!.Replace(' ', ' '));
        Assert.StartsWith("Засёк", await Bot.HandleAsync(Private(user), "начал", Ct));
        Assert.NotNull(Assert.Single(await LinksAsync(user)).ClockInAtUtc);
    }
}
