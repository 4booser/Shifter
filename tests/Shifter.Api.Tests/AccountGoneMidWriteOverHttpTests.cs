using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Repositories;
using Shifter.Application.Features.Auth.Services;
using Shifter.Infrastructure;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

using static Shifter.Api.Tests.Sessions;

namespace Shifter.Api.Tests;

/// <summary>
/// An account removed after a request has read it and before the request
/// writes a row of the account's own: the request is answered as any request
/// from an account that is gone, with the code that says so.
/// </summary>
[Collection("api")]
public sealed class AccountGoneMidWriteOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Has the database remove the account at the very moment the next row of
    /// <paramref name="table"/> for it is written, which is the race with a
    /// deletion made certain: the row's key to the account then finds nobody.
    /// Only that account's rows set it off, and it is taken away when disposed.
    /// The removal goes back with the write the database refuses, so what a
    /// test can read is the answer, not the account's absence.
    /// </summary>
    /// <param name="column">The row's key to the account: the writer's own, or the one a row names somebody else by.</param>
    public static async Task<IAsyncDisposable> GoesAsItWritesAsync(
        WebApplicationFactory<Program> host, string table, int userId, string column = "UserId")
    {
        var name = $"gone_{table.ToLowerInvariant()}_{column.ToLowerInvariant()}_{userId}";

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

            await db.Database.ExecuteSqlRawAsync(
                $$"""
                CREATE FUNCTION {{name}}() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    DELETE FROM "Users" WHERE "Id" = NEW."{{column}}";
                    RETURN NEW;
                END $$;
                CREATE TRIGGER {{name}} BEFORE INSERT ON "{{table}}"
                    FOR EACH ROW WHEN (NEW."{{column}}" = {{userId}}) EXECUTE FUNCTION {{name}}();
                """,
                Ct);
        }

        return new Undo(host, table, name);
    }

    private sealed class Undo(WebApplicationFactory<Program> host, string table, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            using var scope = host.Services.CreateScope();

            await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Database.ExecuteSqlRawAsync(
                $"""DROP TRIGGER IF EXISTS {name} ON "{table}"; DROP FUNCTION IF EXISTS {name}();""");
        }
    }

    private async Task<int> IdOfAsync(string login)
    {
        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .Where(user => user.Login == login)
            .Select(user => user.Id)
            .SingleAsync(Ct);
    }

    private static async Task AssertGoneAsync(HttpResponseMessage answer)
    {
        var body = await answer.Content.ReadAsStringAsync(Ct);

        Assert.True(answer.StatusCode == HttpStatusCode.Unauthorized, $"{(int)answer.StatusCode} {body}");
        Assert.Equal(ErrorCodes.AuthNoAccount, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_password_sign_in_of_an_account_removed_before_its_session_is_written_is_told_the_account_is_gone()
    {
        var login = await RegisterAsync(api, "gonesignin");
        var id = await IdOfAsync(login);

        await using (await GoesAsItWritesAsync(api, "Tokens", id))
        {
            await AssertGoneAsync(await api.CreateClient().PostAsJsonAsync(
                "/shifter/v1/auth/user/login", new { login, password = Password }, Ct));
        }
    }

    [Fact]
    public async Task A_renewal_of_an_account_removed_before_the_next_session_is_written_is_told_the_account_is_gone()
    {
        var login = await RegisterAsync(api, "gonerenew");
        var pair = await EnterAsync(api, login);
        var id = await IdOfAsync(login);

        await using (await GoesAsItWritesAsync(api, "Tokens", id))
        {
            await AssertGoneAsync(await api.RefreshAsync(pair.Refresh));
        }
    }

    [Fact]
    public async Task A_password_half_of_an_account_removed_before_its_ticket_is_written_is_told_the_account_is_gone()
    {
        var signed = await api.SignInAsync("goneticket");

        var setup = await signed.Client.PostAsync("/shifter/v1/auth/2fa/setup", null, Ct);
        var secret = (await setup.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("secret").GetString()!;

        Assert.Equal(
            HttpStatusCode.OK,
            (await signed.Client.PostAsJsonAsync(
                "/shifter/v1/auth/2fa/enable",
                new { code = Totp.Compute(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30) },
                Ct)).StatusCode);

        var id = await IdOfAsync(signed.Login);

        await using (await GoesAsItWritesAsync(api, "SignInTickets", id))
        {
            await AssertGoneAsync(await api.CreateClient().PostAsJsonAsync(
                "/shifter/v1/auth/user/login", new { login = signed.Login, password = Password }, Ct));
        }
    }

    [Fact]
    public async Task A_photo_count_for_an_account_removed_before_it_is_written_says_the_account_is_gone()
    {
        var id = await IdOfAsync(await RegisterAsync(api, "gonephoto"));

        await using (await GoesAsItWritesAsync(api, "PhotoReadings", id))
        {
            using var scope = api.Services.CreateScope();

            var refused = await Assert.ThrowsAsync<UnauthorizedException>(() => scope.ServiceProvider
                .GetRequiredService<IPhotoReadingCount>()
                .TakeAsync(id, DateOnly.FromDateTime(DateTime.UtcNow), 5, Ct));

            Assert.Equal(ErrorCodes.AuthNoAccount, refused.Code);
        }
    }

    /// <summary>
    /// The application with a door that never forgets an answer: an account
    /// seen live once stays live there, so a request from it always gets past
    /// the door and meets a removal only where it writes, which is the race
    /// with a deletion committed while a request is under way.
    /// </summary>
    private WebApplicationFactory<Program> WithADoorThatRemembers()
    {
        var then = DateTime.UtcNow;

        return api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new SessionGate(() => then))));
    }

    /// <summary>A signed-in client on <paramref name="host"/> whose account has just been removed behind its back, after the door saw it live.</summary>
    private async Task<HttpClient> RemovedBehindItsBackAsync(WebApplicationFactory<Program> host, string name)
    {
        var signed = await api.SignInAsync(name, host);

        Assert.Equal(HttpStatusCode.OK, (await signed.Client.GetAsync("/shifter/v1/feed", Ct)).StatusCode);

        var id = await IdOfAsync(signed.Login);

        using var scope = api.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .Where(user => user.Id == id)
            .ExecuteDeleteAsync(Ct);

        return signed.Client;
    }

    [Fact]
    public async Task A_phone_registering_for_an_account_removed_before_its_row_is_written_is_told_the_account_is_gone()
    {
        using var host = WithADoorThatRemembers();
        var client = await RemovedBehindItsBackAsync(host, "gonephone");

        await AssertGoneAsync(await client.PostAsJsonAsync(
            "/shifter/v1/push/device",
            new { token = $"ExponentPushToken[{Guid.NewGuid():N}]", platform = "ios", language = "ru" },
            Ct));
    }

    [Fact]
    public async Task An_event_written_for_an_account_removed_before_it_lands_is_told_the_account_is_gone()
    {
        // Through the money seam rather than a service on the context: the
        // answer is the server's, whichever way the row was written.
        using var host = WithADoorThatRemembers();
        var client = await RemovedBehindItsBackAsync(host, "goneevent");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);

        await AssertGoneAsync(await client.PostAsJsonAsync("/shifter/v1/events", new
        {
            name = "Стоматолог",
            symbol = (string?)null,
            colour = "#64748b",
            start_date = $"{day:yyyy-MM-dd}",
            end_date = $"{day:yyyy-MM-dd}",
            start_time = (string?)null,
            end_time = (string?)null,
            note = (string?)null,
            kind = "ordinary",
            cost = 0,
        }, Ct));
    }

    [Fact]
    public async Task A_clash_a_service_names_for_an_account_that_is_gone_says_the_account_is_gone()
    {
        // The phone is somebody else's, which is a clash the service names
        // itself; asked by an account that no longer exists, the answer is
        // that, not an invitation to sort the phone out.
        using var host = WithADoorThatRemembers();
        var owner = await api.SignInAsync("gonephoneowner", host);
        var token = $"ExponentPushToken[{Guid.NewGuid():N}]";
        var secret = Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()) + "0123456789abcdef";

        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.Client.PostAsJsonAsync(
                "/shifter/v1/push/device", new { token, platform = "ios", language = "ru", install_secret = secret }, Ct)).StatusCode);

        var client = await RemovedBehindItsBackAsync(host, "gonephonetaker");

        await AssertGoneAsync(await client.PostAsJsonAsync(
            "/shifter/v1/push/device", new { token, platform = "ios", language = "ru" }, Ct));
    }

    [Fact]
    public async Task A_reset_letter_for_an_account_removed_as_it_is_made_is_answered_as_an_unknown_address()
    {
        // The form says nothing about which addresses exist, and an account
        // that went while its letter was being made is one that does not.
        var signed = await api.SignInAsync("goneletter");
        var email = $"{signed.Login}@example.test";

        Assert.Equal(
            HttpStatusCode.OK,
            (await signed.Client.PutAsJsonAsync("/shifter/v1/account/avatar/email", new { email }, Ct)).StatusCode);

        await using (await GoesAsItWritesAsync(api, "PasswordResets", await IdOfAsync(signed.Login)))
        {
            var asked = await api.CreateClient().PostAsJsonAsync("/shifter/v1/auth/password/forgot", new { email }, Ct);
            var body = await asked.Content.ReadAsStringAsync(Ct);

            Assert.True(asked.StatusCode == HttpStatusCode.Accepted, $"{(int)asked.StatusCode} {body}");
            Assert.DoesNotContain("dev_token", body);
        }
    }

    [Fact]
    public async Task A_write_naming_another_account_that_is_removed_meanwhile_stays_a_clash()
    {
        // The complaint names the listing's owner, and it is the owner who
        // goes as it is written. The one complaining is still here, so the
        // answer is the clash it always was, and nobody is signed out.
        var owner = await api.SignInAsync("goneowner");
        var replier = await api.SignInAsync("gonereplier");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

        var created = await owner.Client.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар на углу",
            category = "bartender",
            photos = Enumerable.Repeat("data:image/jpeg;base64,AAAA", 3).ToArray(),
            title = "Бармен на вечер",
            date = $"{day:yyyy-MM-dd}",
            start = "18:00",
            end = "23:00",
            pay_amount = 30m,
            pay_period = "hour",
            city = $"Місто{Random.Shared.Next(100_000, 999_999)}",
            slots = 1,
        }, Ct);

        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync(Ct));

        int gig = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetInt32();

        var answered = await replier.Client.PostAsJsonAsync(
            $"/shifter/v1/gigs/{gig}/respond", new { message = "Готов", phone = "+380 50 111 22 33" }, Ct);

        Assert.True(answered.IsSuccessStatusCode, await answered.Content.ReadAsStringAsync(Ct));

        await using (await GoesAsItWritesAsync(api, "GigReports", await IdOfAsync(owner.Login), "TargetUserId"))
        {
            var answer = await replier.Client.PostAsJsonAsync(
                "/shifter/v1/gigs/reports",
                new { kind = "gig", id = gig, reason = "fraud", text = "Просят деньги вперёд", block = false },
                Ct);
            var body = await answer.Content.ReadAsStringAsync(Ct);

            Assert.True(answer.StatusCode == HttpStatusCode.Conflict, $"{(int)answer.StatusCode} {body}");
            Assert.Equal(ErrorCodes.ConflictDuplicate, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
        }

        // And the one who complained is still signed in.
        Assert.Equal(HttpStatusCode.OK, (await replier.Client.GetAsync("/shifter/v1/account/sessions", Ct)).StatusCode);
    }

    /// <summary>
    /// The keys from a row to the account a person's own request writes it
    /// for: their own records, their place on the board and in a team, their
    /// sign-ins, devices and reset letters, and what they did as a manager.
    /// Some are also written for them by somebody else or by the server — a
    /// manager letting them into a team or taking them off it, a webhook or
    /// the bot writing their day — and that does not take them off this list.
    /// A write that finds the account behind any of them gone is told the
    /// account is gone: at the door by the keys <see cref="AccountGone"/>
    /// names, a reset letter by the same answer as an unknown address, and
    /// everything else by the rule that answers a write which lost while the
    /// account asking was being removed. This list is the reckoning of where
    /// that is needed, kept against the schema.
    /// </summary>
    private static readonly string[] WrittenForTheWriter =
    [
        "FK_AssistantMessages_Users_UserId",
        "FK_Availabilities_Users_UserId",
        "FK_CoverOffers_Users_ClaimantUserId",
        "FK_DailyBriefs_Users_UserId",
        "FK_DayAudits_Users_UserId",
        "FK_Days_Users_UserId",
        "FK_DeviceTokens_Users_UserId",
        "FK_Documents_Users_UserId",
        "FK_EventTemplates_Users_UserId",
        "FK_Events_Users_UserId",
        "FK_ExpenseRules_Users_UserId",
        "FK_Expenses_Users_UserId",
        "FK_GigBlocks_Users_UserId",
        "FK_GigContactViews_Users_ViewerUserId",
        "FK_GigListings_Users_OwnerUserId",
        "FK_GigReports_Users_ReporterUserId",
        "FK_GigResponses_Users_UserId",
        "FK_GigReviews_Users_AuthorUserId",
        "FK_GigSeekers_Users_UserId",
        "FK_Goals_Users_UserId",
        "FK_Handovers_Users_UpdatedByUserId",
        "FK_LeaveRequests_Users_DecidedByUserId",
        "FK_LeaveRequests_Users_UserId",
        "FK_Locations_Users_UserId",
        "FK_PasswordResets_Users_UserId",
        "FK_Payouts_Users_UserId",
        "FK_PeriodSettlements_Users_UserId",
        "FK_PhotoReadings_Users_UserId",
        "FK_PlannedAssignments_Users_CreatedByUserId",
        "FK_PushSubscriptions_Users_UserId",
        "FK_Rosters_Users_UserId",
        "FK_Sales_Users_UserId",
        "FK_ShiftSwaps_Users_ProposerUserId",
        "FK_Shifts_Users_UserId",
        "FK_SignInTickets_Users_UserId",
        "FK_StopItems_Users_ClearedByUserId",
        "FK_StopItems_Users_RaisedByUserId",
        "FK_TaxProfiles_Users_UserId",
        "FK_TeamFormerMembers_Users_UserId",
        "FK_TeamJoinRequests_Users_UserId",
        "FK_TeamMembers_Users_UserId",
        "FK_TeamPools_Users_EnteredByUserId",
        "FK_TelegramLinkCodes_Users_UserId",
        "FK_Tokens_Users_UserId",
        "FK_WebhookEndpoints_Users_UserId",
    ];

    /// <summary>
    /// The keys only ever written naming somebody other than the one asking —
    /// the owner of a shift or a listing, the person blocked, reviewed or asked
    /// to swap, a member put on the plan — or by the server on its own: a
    /// cheer for a goal, an urgent shift sent out, a chat the bot linked.
    /// Somebody else gone while the writer is still here is the clash it
    /// always was.
    /// </summary>
    private static readonly string[] WrittenForSomebodyElse =
    [
        "FK_CoverOffers_Users_OwnerUserId",
        "FK_GigBlocks_Users_BlockedUserId",
        "FK_GigReports_Users_TargetUserId",
        "FK_GigReviews_Users_TargetUserId",
        "FK_GigUrgentAlerts_Users_UserId",
        "FK_GoalCheers_Users_UserId",
        "FK_PlannedAssignments_Users_UserId",
        "FK_ShiftSwaps_Users_TargetUserId",
        "FK_TelegramLinks_Users_UserId",
    ];

    [Fact]
    public async Task Every_key_to_an_account_is_reckoned_with()
    {
        using var scope = api.Services.CreateScope();

        string[] keys = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Database
            .SqlQueryRaw<string>(
                """SELECT conname AS "Value" FROM pg_constraint WHERE contype = 'f' AND confrelid = '"Users"'::regclass""")
            .ToArrayAsync(Ct);

        Assert.Empty(WrittenForTheWriter.Intersect(WrittenForSomebodyElse));
        Assert.Equal(
            WrittenForTheWriter.Concat(WrittenForSomebodyElse).Order(StringComparer.Ordinal),
            keys.Order(StringComparer.Ordinal));
    }
}
