using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Brief;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// Nothing about an account leaves for an outside service until its owner has
/// said it may: not the month's money and the questions asked, to the model
/// that words the brief and the assistant, and not a photographed rota or
/// receipt, to the service that reads it.
/// </summary>
[Collection("api")]
public sealed class OutsideConsentOverHttpTests(Api api)
{
    private const string ModelHost = "generativelanguage.googleapis.com";

    private const string Place = "Ресторан «Сад»";
    private const string Shift = "Сад — вечер";

    /// <summary>The server's own today: a brief for a day further than one from it is never the model's, so the day the model is asked about has to be this one.</summary>
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static readonly string Day = $"{Today:yyyy-MM-dd}";
    private static readonly string MonthFrom = $"{new DateOnly(Today.Year, Today.Month, 1):yyyy-MM-dd}";
    private static readonly string MonthTo =
        $"{new DateOnly(Today.Year, Today.Month, DateTime.DaysInMonth(Today.Year, Today.Month)):yyyy-MM-dd}";

    // ==== The model that words the brief and the assistant ====

    [Fact]
    public async Task A_new_account_has_agreed_to_nothing_and_its_profile_says_so()
    {
        var (client, _) = await api.SignInAsync("agreednothing");

        var consents = await Read(await client.GetAsync("/shifter/v1/account/consents"));

        Assert.False(consents.GetProperty("model_wording").GetBoolean());
        Assert.False(consents.GetProperty("photo_reading").GetBoolean());

        // The test server has neither key, and says so, so no client offers a
        // switch that would change nothing.
        Assert.False(consents.GetProperty("model_available").GetBoolean());
        Assert.False(consents.GetProperty("photo_available").GetBoolean());

        var profile = await Read(await client.GetAsync("/shifter/v1/account"));

        Assert.False(profile.GetProperty("model_wording").GetBoolean());
        Assert.False(profile.GetProperty("photo_reading").GetBoolean());
    }

    [Fact]
    public async Task Until_its_owner_agrees_the_brief_the_answer_and_the_report_are_worded_here_and_nothing_leaves()
    {
        // A server with the model's key set, as production has it: the only
        // thing between this account and the model is that nobody agreed.
        var (host, outside) = Keyed();

        await using var served = host;

        var (client, _) = await api.SignInAsync("notasked", host);

        await WorkedDayAsync(client);

        var brief = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));
        var answer = await AskAsync(client, "сколько я заработал?");
        var report = await Read(await client.GetAsync($"/shifter/v1/assistant/report?from={MonthFrom}&to={MonthTo}"));

        Assert.Equal("local", brief.GetProperty("source").GetString());
        Assert.Equal("local", answer.GetProperty("source").GetString());
        Assert.Equal("local", report.GetProperty("source").GetString());

        // And nothing goes later either, which the page says under the words.
        Assert.False(brief.GetProperty("model_wording").GetBoolean());

        // Written all the same: the words are this application's own.
        Assert.NotEqual("", brief.GetProperty("body").GetString());
        Assert.NotEqual("", answer.GetProperty("text").GetString());
        Assert.NotEmpty(report.GetProperty("paragraphs").EnumerateArray());

        Assert.Empty(outside.ToTheModel);
    }

    [Fact]
    public async Task Once_agreed_the_model_words_all_three_and_learns_neither_the_shift_nor_the_place_by_name()
    {
        var (host, outside) = Keyed();

        await using var served = host;

        var (client, _) = await api.SignInAsync("agreed", host);

        await WorkedDayAsync(client);

        var consents = await Read(await client.PutAsJsonAsync(
            "/shifter/v1/account/consents", new { model_wording = true }));

        Assert.True(consents.GetProperty("model_wording").GetBoolean());
        Assert.True(consents.GetProperty("model_available").GetBoolean());

        // The brief: the model's paragraph under this application's headline,
        // from the next visit on. The first is answered in our own words while
        // the model words it.
        outside.Wording = """{"body":"Месяц идёт ровно.","tip":"Берегите силы к вечеру.","mood":"🙂"}""";

        var first = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));

        Assert.Equal("local", first.GetProperty("source").GetString());

        await api.BriefWordingsAsync(host.Services);

        var brief = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));

        Assert.Equal("model", brief.GetProperty("source").GetString());
        Assert.Equal("Месяц идёт ровно.", brief.GetProperty("body").GetString());

        // The headline names the shift, and is written here for that reason.
        Assert.Contains(Shift, brief.GetProperty("headline").GetString());

        var toldForBrief = Prompt(Assert.Single(outside.ToTheModel));

        Assert.DoesNotContain("Сад", toldForBrief);
        Assert.Contains("18:00", toldForBrief);

        // An answer: the place goes out under a stand-in and comes back named.
        outside.Wording = "Больше всего принесло МЕСТО_1.";

        var answer = await AskAsync(client, "где я заработал больше всего?");

        Assert.Equal("model", answer.GetProperty("source").GetString());
        Assert.Equal($"Больше всего принесло {Place}.", answer.GetProperty("text").GetString());

        var toldForAnswer = Prompt(outside.ToTheModel[1]);

        Assert.DoesNotContain("Сад", toldForAnswer);
        Assert.Contains("МЕСТО_1", toldForAnswer);

        // The question itself goes as it was typed, which is what the screen
        // says of it.
        Assert.Contains("где я заработал больше всего?", toldForAnswer);

        // The report, the same way.
        outside.Wording = "Месяц прошёл спокойно.\n\nПочти всё принесло МЕСТО_1.";

        var report = await Read(await client.GetAsync($"/shifter/v1/assistant/report?from={MonthFrom}&to={MonthTo}"));

        Assert.Equal("model", report.GetProperty("source").GetString());
        Assert.Equal(
            ["Месяц прошёл спокойно.", $"Почти всё принесло {Place}."],
            report.GetProperty("paragraphs").EnumerateArray().Select(one => one.GetString()));

        Assert.Equal(3, outside.ToTheModel.Length);
        Assert.DoesNotContain("Сад", Prompt(outside.ToTheModel[2]));
    }

    [Fact]
    public async Task An_answer_that_bends_a_stand_in_out_of_shape_is_not_shown_and_ours_is()
    {
        var (host, outside) = Keyed();

        await using var served = host;

        var (client, _) = await api.SignInAsync("bent", host);

        await WorkedDayAsync(client);
        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }));

        outside.Wording = "Больше всего вы заработали в МЕСТЕ_1.";

        var answer = await AskAsync(client, "где я заработал больше всего?");

        // The model was asked, and what it said could not be traced back to a
        // place: the reader gets the answer counted here, and no stand-in.
        Assert.Single(outside.ToTheModel);
        Assert.Equal("local", answer.GetProperty("source").GetString());
        Assert.DoesNotContain("МЕСТ", answer.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Words_with_a_sum_the_facts_do_not_hold_are_not_shown_and_ours_are()
    {
        var (host, outside) = Keyed();

        await using var served = host;

        var (client, _) = await api.SignInAsync("numbers", host);

        // Four hours at 400 an hour: 1 600 earned this month.
        await WorkedDayAsync(client);
        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }));

        outside.Wording = "За месяц вы заработали 1\u00A0600 ₴ за 4 часа.";

        var right = await AskAsync(client, "сколько я заработал?");

        Assert.Equal("model", right.GetProperty("source").GetString());
        Assert.Equal("За месяц вы заработали 1\u00A0600 ₴ за 4 часа.", right.GetProperty("text").GetString());

        // The model miscounted. Its sentence reads as a fact from the app, so
        // the reader gets the one counted here instead.
        outside.Wording = "За месяц вы заработали 2\u00A0600 ₴ за 4 часа.";

        var wrong = await AskAsync(client, "сколько я заработал?");

        Assert.Equal("local", wrong.GetProperty("source").GetString());
        Assert.DoesNotContain("2\u00A0600", wrong.GetProperty("text").GetString());

        // A guess in the question is not a fact either: agreed with, it would
        // read as the app confirming it.
        outside.Wording = "Да, за месяц вы заработали 9\u00A0000 ₴.";

        var echoed = await AskAsync(client, "я заработал 9 000?");

        Assert.Equal("local", echoed.GetProperty("source").GetString());

        // The report, the same way.
        outside.Wording = "Месяц прошёл спокойно.\n\nВсего 1\u00A0700 ₴.";

        var report = await Read(await client.GetAsync($"/shifter/v1/assistant/report?from={MonthFrom}&to={MonthTo}"));

        Assert.Equal("local", report.GetProperty("source").GetString());
        Assert.DoesNotContain(
            report.GetProperty("paragraphs").EnumerateArray(),
            paragraph => paragraph.GetString()!.Contains("1\u00A0700"));

        outside.Wording = "Месяц прошёл спокойно.\n\nВсего 1\u00A0600 ₴.";

        Assert.Equal(
            "model",
            (await Read(await client.GetAsync($"/shifter/v1/assistant/report?from={MonthFrom}&to={MonthTo}")))
                .GetProperty("source").GetString());
    }

    [Fact]
    public async Task Taking_the_consent_back_takes_the_models_words_off_todays_brief()
    {
        var (host, outside) = Keyed();

        await using var served = host;

        var (client, _) = await api.SignInAsync("takenback", host);

        await WorkedDayAsync(client);
        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }));

        outside.Wording = """{"body":"Слова модели.","tip":"","mood":"🙂"}""";

        await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));
        await api.BriefWordingsAsync(host.Services);

        var worded = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));

        Assert.Equal("model", worded.GetProperty("source").GetString());

        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = false }));

        // The same day and the same money: before, that was reason enough to
        // show what was kept.
        var after = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));

        Assert.Equal("local", after.GetProperty("source").GetString());
        Assert.NotEqual("Слова модели.", after.GetProperty("body").GetString());
        Assert.Single(outside.ToTheModel);

        // And given again, the day's brief does not wait for the month's
        // total to move before the model is asked.
        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }));

        await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));
        await api.BriefWordingsAsync(host.Services);

        var again = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));

        Assert.Equal("model", again.GetProperty("source").GetString());
        Assert.Equal(2, outside.ToTheModel.Length);
    }

    [Fact]
    public async Task A_model_that_hangs_holds_up_nothing_and_its_words_are_there_on_the_next_visit()
    {
        var (host, outside) = Keyed();

        await using var served = host;

        var ct = TestContext.Current.CancellationToken;

        // The same road once on another account first, the model answering,
        // so what is timed below is the brief and not the first request this
        // host ever served down it.
        var (warm, _) = await api.SignInAsync("hungwarm", host);

        await WorkedDayAsync(warm);
        await Read(await warm.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }, ct));

        outside.Wording = """{"body":"Слова модели.","tip":"Берегите силы.","mood":"🙂"}""";

        await Read(await warm.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct));
        await api.BriefWordingsAsync(host.Services);
        await Read(await warm.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct));

        var (client, login) = await api.SignInAsync("hung", host);

        await WorkedDayAsync(client);
        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }, ct));

        outside.Hang();

        var watch = Stopwatch.StartNew();
        var brief = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct));

        watch.Stop();

        // Our own words, at once, while the model has not answered, and said
        // to be ours only until the model's are in.
        Assert.Equal("local", brief.GetProperty("source").GetString());
        Assert.True(brief.GetProperty("model_wording").GetBoolean());
        Assert.StartsWith("В этом месяце", brief.GetProperty("body").GetString());
        Assert.InRange(watch.ElapsedMilliseconds, 0, 299);

        outside.Release();
        await api.BriefWordingsAsync(host.Services);

        var after = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct));

        Assert.Equal("model", after.GetProperty("source").GetString());
        Assert.Equal("Слова модели.", after.GetProperty("body").GetString());

        // The headline stays ours, and the model was asked once for each.
        Assert.Equal(brief.GetProperty("headline").GetString(), after.GetProperty("headline").GetString());
        Assert.Equal(2, outside.ToTheModel.Length);

        // Kept against the same month's money our own words were written for.
        using var scope = host.Services.CreateScope();

        var kept = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().DailyBriefs
            .Where(row => row.User!.Login == login)
            .SingleAsync(ct);

        Assert.Equal("model", kept.Source);
        Assert.Equal(1600m, kept.EarnedAtWriting);
    }

    [Fact]
    public async Task Words_the_model_finishes_after_the_consent_is_taken_back_are_not_kept()
    {
        var (host, outside) = Keyed();

        await using var served = host;

        var ct = TestContext.Current.CancellationToken;
        var (client, login) = await api.SignInAsync("hungtakenback", host);

        await WorkedDayAsync(client);
        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }, ct));

        outside.Wording = """{"body":"Слова модели.","tip":"","mood":"🙂"}""";
        outside.Hang();

        await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct));

        // The model has the month and is thinking when the owner says no.
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (outside.ToTheModel.Length == 0 && DateTime.UtcNow < deadline) await Task.Delay(10, ct);

        Assert.Single(outside.ToTheModel);

        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = false }, ct));

        outside.Release();
        await api.BriefWordingsAsync(host.Services);

        using var scope = host.Services.CreateScope();

        var sources = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().DailyBriefs
            .Where(row => row.User!.Login == login)
            .Select(row => row.Source)
            .ToArrayAsync(ct);

        Assert.DoesNotContain("model", sources);

        var brief = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct));

        Assert.Equal("local", brief.GetProperty("source").GetString());
        Assert.NotEqual("Слова модели.", brief.GetProperty("body").GetString());
    }

    [Theory]
    [InlineData("ru")]
    // A day keeps one brief in whichever language it was asked in first, so
    // the model's words in Ukrainian stand in the way of the Russian ones.
    [InlineData("uk")]
    public async Task Words_the_model_wrote_before_anybody_was_asked_are_not_shown_to_an_account_that_has_not_agreed(string kept)
    {
        // Every account that opened its calendar on the day this was released
        // is here: the model's words for today are already in the table, and
        // the answer to "may it?" is the one every account starts with.
        var (host, outside) = Keyed();

        await using var served = host;

        var (client, login) = await api.SignInAsync($"wordedbefore{kept}", host);
        var ct = TestContext.Current.CancellationToken;

        await WorkedDayAsync(client);

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
            var userId = await db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(ct);

            // Kept under the same day's money, which until now was the whole
            // of the reason to show a kept brief again.
            var month = await scope.ServiceProvider.GetRequiredService<BriefService>()
                .GatherAsync(userId, DateOnly.Parse(Day), ct);

            db.DailyBriefs.Add(new DailyBrief
            {
                UserId = userId,
                Date = DateOnly.Parse(Day),
                Headline = "Заголовок модели",
                Body = "Слова модели.",
                Source = "model",
                Language = kept,
                EarnedAtWriting = month.MonthEarned,
                ProjectedAtWriting = month.ProjectedMonth,
            });

            await db.SaveChangesAsync(ct);
        }

        var brief = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));

        Assert.Equal("local", brief.GetProperty("source").GetString());
        Assert.NotEqual("Слова модели.", brief.GetProperty("body").GetString());
        Assert.Empty(outside.ToTheModel);

        // Not shown, and not kept for a later day either.
        using (var scope = host.Services.CreateScope())
        {
            var left = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().DailyBriefs
                .Where(row => row.User!.Login == login)
                .Select(row => row.Source)
                .ToArrayAsync(ct);

            Assert.Equal(["local"], left);
        }
    }

    [Fact]
    public async Task Our_own_words_follow_the_page_s_money_settings_and_switching_them_keeps_one_brief()
    {
        var (client, login) = await api.SignInAsync("briefstyle");
        var ct = TestContext.Current.CancellationToken;

        await WorkedDayAsync(client);

        static string Flat(JsonElement brief) => brief.GetProperty("body").GetString()!.Replace('\u00a0', ' ');

        // Four hours at 400: «zł» behind the sum on the page is «zł» in the words.
        var zloty = Flat(await Read(await client.GetAsync(
            $"/shifter/v1/brief/today?date={Day}&lang=ru&mark=zł&before=false&decimals=2&group=true&base=UAH", ct)));

        Assert.Contains("1 600 zł", zloty);
        Assert.DoesNotContain("₴", zloty);

        // The phone asks with nothing and is answered in the default.
        Assert.Contains("₴1 600", Flat(await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct))));

        // «No mark» is a setting too, not a missing one.
        var bare = Flat(await Read(await client.GetAsync(
            $"/shifter/v1/brief/today?date={Day}&lang=ru&mark=&before=true", ct)));

        Assert.Contains("1 600", bare);
        Assert.DoesNotContain("₴", bare);

        // Switching back and forth wrote the day's brief once.
        using (var scope = api.Services.CreateScope())
        {
            var kept = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().DailyBriefs
                .Where(row => row.User!.Login == login)
                .Select(row => row.Id)
                .ToArrayAsync(ct);

            Assert.Single(kept);
        }

        // The assistant writes the page's comma and spaces: an English page
        // reads «₴1,600» in «Доход», and the report says it the same way.
        var report = await Read(await client.GetAsync(
            $"/shifter/v1/assistant/report?from={MonthFrom}&to={MonthTo}&lang=en&mark=₴&before=true&decimals=2&group=true&base=UAH", ct));

        Assert.Contains("₴1,600", report.GetProperty("summary").GetString());
    }

    // ==== The service that reads a photo ====

    [Fact]
    public async Task A_photo_is_read_only_for_an_account_that_agreed_and_leaves_as_the_picture_alone()
    {
        var (host, outside) = Keyed();

        await using var served = host;

        var (client, _) = await api.SignInAsync("photo", host);

        // Not agreed: refused with a code the client answers by asking, and
        // the photo goes nowhere.
        foreach (var refused in new[]
        {
            await client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo()),
            await client.PostAsync("/shifter/v1/import/schedule", Photo(("employee", "Олена"), ("year", "2026"), ("month", "11"))),
        })
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(
                "consent.photo",
                (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }

        Assert.Empty(outside.ToTheReader);

        var consents = await Read(await client.PutAsJsonAsync(
            "/shifter/v1/account/consents", new { photo_reading = true }));

        // One was asked for and one was given.
        Assert.True(consents.GetProperty("photo_reading").GetBoolean());
        Assert.False(consents.GetProperty("model_wording").GetBoolean());

        outside.Reading = """{"amount":"182.50","date":null,"merchant":"Сільпо","currency":"UAH"}""";

        var receipt = await Read(await client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo()));

        Assert.Equal(182.50m, receipt.GetProperty("amount").GetDecimal());

        outside.Reading = """{"days":[{"date":"2026-11-03","name":"Вечер","start":"18:00","end":"02:00"}]}""";

        var rota = await Read(await client.PostAsync(
            "/shifter/v1/import/schedule", Photo(("employee", "Олена"), ("year", "2026"), ("month", "11"))));

        Assert.Single(rota.GetProperty("days").EnumerateArray());

        // Both went out as the picture and nothing else: the camera's notes on
        // where, on what and when are not in what the reader was sent, and the
        // picture is byte for byte the one inside the upload.
        Assert.Equal(2, outside.ToTheReader.Length);

        foreach (var sent in outside.ToTheReader)
        {
            using var document = JsonDocument.Parse(sent);

            var source = document.RootElement
                .GetProperty("messages")[0].GetProperty("content")[0].GetProperty("source");

            Assert.Equal("image/jpeg", source.GetProperty("media_type").GetString());
            Assert.Equal(Jpeg, Convert.FromBase64String(source.GetProperty("data").GetString()!));
        }
    }

    [Fact]
    public async Task Agreeing_to_one_is_not_agreeing_to_the_other()
    {
        var (host, outside) = Keyed();

        await using var served = host;

        var (wording, _) = await api.SignInAsync("onlywording", host);

        await Read(await wording.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }));

        Assert.Equal(
            HttpStatusCode.Conflict,
            (await wording.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo())).StatusCode);

        var (reading, _) = await api.SignInAsync("onlyreading", host);

        await Read(await reading.PutAsJsonAsync("/shifter/v1/account/consents", new { photo_reading = true }));

        var brief = await Read(await reading.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru"));

        Assert.Equal("local", brief.GetProperty("source").GetString());

        Assert.Empty(outside.ToTheReader);
        Assert.Empty(outside.ToTheModel);

        // A change that names one leaves the other where it was.
        var both = await Read(await reading.PutAsJsonAsync(
            "/shifter/v1/account/consents", new { model_wording = true }));

        Assert.True(both.GetProperty("model_wording").GetBoolean());
        Assert.True(both.GetProperty("photo_reading").GetBoolean());
    }

    [Fact]
    public async Task A_server_with_no_reader_says_so_before_it_asks_anybody_to_agree()
    {
        // No key for the reader, as on a server where it was never set up.
        // The clients read 404 as "not here" and hide the button; being asked
        // to agree to something that is not there would be the wrong question.
        var (client, _) = await api.SignInAsync("noreader");

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo())).StatusCode);
    }

    // ==== The pieces ====

    /// <summary>
    /// The outside services, none of which is there. What each was sent is
    /// kept; the model and the reader answer with what a test chose, and
    /// anything else that calls out is told its service is down.
    /// </summary>
    private sealed class Outside : IHttpClientFactory
    {
        private readonly List<(bool Model, string Body)> _seen = [];

        /// <summary>The text the model answers every prompt with.</summary>
        public string Wording { get; set; } = "";

        /// <summary>The text the photo reader answers with.</summary>
        public string Reading { get; set; } = "{}";

        private TaskCompletionSource _released = Released();

        private static TaskCompletionSource Released()
        {
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            released.SetResult();

            return released;
        }

        /// <summary>From now on the model hangs: it answers ten seconds late, or when <see cref="Release"/> is called.</summary>
        public void Hang() => _released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The model answers what it was hanging on.</summary>
        public void Release() => _released.TrySetResult();

        public string[] ToTheModel => Sent(model: true);

        public string[] ToTheReader => Sent(model: false);

        private string[] Sent(bool model)
        {
            lock (_seen) return _seen.Where(call => call.Model == model).Select(call => call.Body).ToArray();
        }

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(Outside outside) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var uri = request.RequestUri!;
                var model = uri.Host == ModelHost;

                // The reader is told apart by where its messages are posted.
                if (!model && uri.AbsolutePath != "/v1/messages")
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);

                lock (outside._seen) outside._seen.Add((model, body));

                if (model) await Task.WhenAny(outside._released.Task, Task.Delay(TimeSpan.FromSeconds(10), ct));

                object reply = model
                    ? new { candidates = new[] { new { content = new { parts = new[] { new { text = outside.Wording } } } } } }
                    : new { content = new[] { new { type = "text", text = outside.Reading } } };

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reply) };
            }
        }
    }

    /// <summary>The same application with both keys set and the outside world replaced.</summary>
    private (WebApplicationFactory<Program> Host, Outside Outside) Keyed()
    {
        var outside = new Outside();

        var host = api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Brief:ApiKey", "a-key-nobody-honours");
            builder.UseSetting("Import:ApiKey", "a-key-nobody-honours");
            builder.ConfigureTestServices(services => services.AddSingleton<IHttpClientFactory>(outside));
        });

        return (host, outside);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> AskAsync(HttpClient client, string text)
        => await Read(await client.PostAsJsonAsync("/shifter/v1/assistant/ask", new
        {
            text,
            from = MonthFrom,
            to = MonthTo,
            today = Day,
        }));

    /// <summary>
    /// The prompt as the model reads it. The facts inside are written as JSON,
    /// which may spell a letter as \uXXXX; a name hidden only by that spelling
    /// would not be hidden, so it is undone before anything is looked for.
    /// </summary>
    private static string Prompt(string sent)
    {
        using var document = JsonDocument.Parse(sent);

        var text = document.RootElement
            .GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;

        return Regex.Replace(
            text,
            @"\\u([0-9A-Fa-f]{4})",
            match => ((char)Convert.ToInt32(match.Groups[1].Value, 16)).ToString());
    }

    /// <summary>A place, a shift at it named after it, and one worked day: enough for the brief to have a shift to name and the assistant a place.</summary>
    private static async Task WorkedDayAsync(HttpClient client)
    {
        var place = await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name = Place,
            address = (string?)null,
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 10,
            pay_anchor = (DateOnly?)null,
            overtime_weekly_hours = 40d,
            overtime_multiplier = 1.5m,
            night_multiplier = 1m,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            tip_out_of_tips_percent = 0m,
            tip_out_of_sales_percent = 0m,
            meal_deduction = 0m,
            tax_percent = 0m,
            tax_tips = false,
            holiday_percent = 0m,
            currency = (string?)null,
        }));

        var shift = await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = Shift,
            symbol = (string?)null,
            location_id = place.GetProperty("id").GetInt32(),
            start_time = "18:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 400m,
            break_minutes = 0,
        }));

        await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{Day}", new
        {
            shifts = new[]
            {
                new
                {
                    shift_id = shift.GetProperty("id").GetInt32(),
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
        }));
    }

    // An 8×6 picture as an ordinary encoder writes it, with nothing around the
    // pixels: what a photo has to arrive at the reader as.
    private static readonly byte[] Jpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAASABIAAD/wAARCAAGAAgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIE"
        + "AwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNk"
        + "ZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3"
        + "+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHB"
        + "CSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOk"
        + "paanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9sAQwAJCQkJCQkQCQkQFhAQEBYeFhYWFh4mHh4eHh4m"
        + "LiYmJiYmJi4uLi4uLi4uNzc3Nzc3QEBAQEBISEhISEhISEhI/9sAQwELDAwSERIfEREfSzMqM0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tL"
        + "S0tLS0tLS0tLS0tLS0tLS0tLS0tL/90ABAAB/9oADAMBAAIRAxEAPwCDSPC1tx0rpP8AhFrb2qfSO1dJTpzfLuXluMrewj7x/9k=");

    /// <summary>
    /// The upload: that picture as a phone hands it over, with an EXIF block
    /// and an XMP packet after the header, both naming the place, and whatever
    /// fields the endpoint takes beside it.
    /// </summary>
    private static MultipartFormDataContent Photo(params (string Name, string Value)[] fields)
    {
        static byte[] Segment(string body)
        {
            var bytes = Encoding.Latin1.GetBytes(body);

            return [0xFF, 0xE1, (byte)((bytes.Length + 2) >> 8), (byte)(bytes.Length + 2), .. bytes];
        }

        byte[] camera =
        [
            .. Jpeg[..20],
            .. Segment("Exif\0\0MM\0*\0\0\0\u0008\0\0GPS 50 deg 27 min N, 30 deg 31 min E"),
            .. Segment("http://ns.adobe.com/xap/1.0/\0<x:xmpmeta>GPS 50 deg 27 min N</x:xmpmeta>"),
            .. Jpeg[20..],
        ];

        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(camera);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "photo", "photo.jpg");

        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);

        return form;
    }
}
