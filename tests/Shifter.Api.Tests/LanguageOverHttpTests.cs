using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// The daily brief and the assistant answer in the language the page asked
/// in, whichever was asked first that day, and a language asked for again
/// is not written again.
/// </summary>
[Collection("api")]
public sealed class LanguageOverHttpTests(Api api)
{
    private const string ModelHost = "generativelanguage.googleapis.com";

    /// <summary>The server's own today: only a brief for it is kept and worded by the model.</summary>
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static readonly string Day = $"{Today:yyyy-MM-dd}";

    /// <summary>Letters Ukrainian does not have: a sentence holding one is not Ukrainian.</summary>
    private static readonly Regex RussianOnly = new("[ыэъё]", RegexOptions.IgnoreCase);

    // ==== The brief ====

    [Theory]
    [InlineData("ru", "uk")]
    [InlineData("uk", "ru")]
    public async Task A_brief_asked_in_another_language_the_same_day_is_written_in_it_and_kept(string first, string second)
    {
        var (host, model) = Keyed();

        await using var served = host;

        var (client, login) = await api.SignInAsync($"brieflang{first}", host);
        var ct = TestContext.Current.CancellationToken;

        await WorkedDayAsync(client);
        await Read(await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }, ct));

        // Each language is answered in our own words first, and the model's
        // follow on the next visit.
        async Task<JsonElement> WordedAsync(string lang)
        {
            var ours = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang={lang}", ct));

            Assert.Equal("local", ours.GetProperty("source").GetString());

            await api.BriefWordingsAsync(host.Services);

            var worded = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang={lang}", ct));

            // The model's words go into the row ours were written to, and the
            // moment it was written is said the same way by the request that
            // wrote it and by every read after: to the microsecond the table
            // keeps, not to the finer tick of the clock that wrote it.
            Assert.Equal(ours.GetProperty("written_at").GetString(), worded.GetProperty("written_at").GetString());

            return worded;
        }

        var before = await WordedAsync(first);

        Assert.Equal(Words[first], before.GetProperty("body").GetString());
        Assert.Equal(1, model.Calls);

        // The other language the same day: written in it, not handed back in
        // the first one.
        var after = await WordedAsync(second);

        Assert.Equal(Words[second], after.GetProperty("body").GetString());
        Assert.Equal("model", after.GetProperty("source").GetString());
        Assert.Equal(2, model.Calls);

        // And asked again in it, with the month where it was: kept, and the
        // model is not asked a third time.
        var again = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang={second}", ct));

        Assert.Equal(Words[second], again.GetProperty("body").GetString());
        Assert.Equal(2, model.Calls);

        // Back to the first language: its words were kept beside the second's,
        // so they are read back rather than written again.
        var back = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang={first}", ct));

        await api.BriefWordingsAsync(host.Services);

        Assert.Equal(Words[first], back.GetProperty("body").GetString());
        Assert.Equal("model", back.GetProperty("source").GetString());
        Assert.Equal(before.GetProperty("written_at").GetString(), back.GetProperty("written_at").GetString());
        Assert.Equal(2, model.Calls);

        using var scope = host.Services.CreateScope();

        var kept = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().DailyBriefs
            .Where(row => row.User!.Login == login)
            .OrderBy(row => row.Language)
            .Select(row => row.Language)
            .ToArrayAsync(ct);

        Assert.Equal(["ru", "uk"], kept);
    }

    [Fact]
    public async Task Our_own_brief_follows_the_language_too_and_ua_reads_as_ukrainian()
    {
        var (client, _) = await api.SignInAsync("brieflocal");
        var ct = TestContext.Current.CancellationToken;

        await WorkedDayAsync(client);

        var russian = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct));
        var ukrainian = await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ua", ct));

        Assert.StartsWith("В этом месяце", russian.GetProperty("body").GetString());
        Assert.StartsWith("Цього місяця", ukrainian.GetProperty("body").GetString());
    }

    [Fact]
    public async Task Briefs_older_than_a_week_are_cleared_when_a_new_one_is_written()
    {
        var (client, login) = await api.SignInAsync("briefold");
        var ct = TestContext.Current.CancellationToken;

        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
            var userId = await db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(ct);

            db.DailyBriefs.Add(new Shifter.Domain.Entities.DailyBrief
            {
                UserId = userId,
                Date = Today.AddDays(-30),
                Headline = "Old",
                Body = "Old",
                Source = "local",
                Language = "ru",
            });

            await db.SaveChangesAsync(ct);
        }

        await Read(await client.GetAsync($"/shifter/v1/brief/today?date={Day}&lang=ru", ct));

        using (var scope = api.Services.CreateScope())
        {
            var dates = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().DailyBriefs
                .Where(row => row.User!.Login == login)
                .Select(row => row.Date)
                .ToArrayAsync(ct);

            Assert.Equal([Today], dates);
        }
    }

    [Fact]
    public async Task The_daily_sweep_clears_briefs_older_than_a_week_of_people_who_stopped_coming()
    {
        var (_, login) = await api.SignInAsync("briefswept");
        var ct = TestContext.Current.CancellationToken;

        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
            var userId = await db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(ct);

            // A week ago is still kept, as the writer keeps it; a day more is not.
            foreach (var (date, language) in new[]
            {
                (Today.AddDays(-30), "ru"),
                (Today.AddDays(-8), "uk"),
                (Today.AddDays(-7), "ru"),
                (Today, "ru"),
                (Today, "uk"),
            })
            {
                db.DailyBriefs.Add(new Shifter.Domain.Entities.DailyBrief
                {
                    UserId = userId,
                    Date = date,
                    Headline = "Brief",
                    Body = "Brief",
                    Source = "local",
                    Language = language,
                });
            }

            await db.SaveChangesAsync(ct);
        }

        using (var scope = api.Services.CreateScope())
        {
            // Swept at noon of the day the rows were laid out by, whatever the
            // clock has done since.
            Assert.True(await Shifter.Application.Features.Brief.BriefSweeper.SweepAsync(
                scope.ServiceProvider, Today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), ct) >= 2);

            var left = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().DailyBriefs
                .Where(row => row.User!.Login == login)
                .OrderBy(row => row.Date).ThenBy(row => row.Language)
                .Select(row => new { row.Date, row.Language })
                .ToArrayAsync(ct);

            Assert.Equal(
                [(Today.AddDays(-7), "ru"), (Today, "ru"), (Today, "uk")],
                left.Select(row => (row.Date, row.Language)));
        }
    }

    // ==== The assistant ====

    [Fact]
    public async Task The_assistant_answers_reports_and_makes_its_case_in_ukrainian()
    {
        var (client, _) = await api.SignInAsync("assistantuk");
        var ct = TestContext.Current.CancellationToken;

        // Months at one place: enough for the case to have a point to make.
        var shift = await WorkedDayAsync(client);

        await WorkAsync(client, shift, Today.AddMonths(-7));

        var monthFrom = new DateOnly(Today.Year, Today.Month, 1);

        var answer = await Read(await client.PostAsJsonAsync("/shifter/v1/assistant/ask", new
        {
            text = "Скільки я заробив цього місяця?",
            from = monthFrom,
            to = Today,
            today = Today,
            lang = "uk",
        }, ct));
        var text = answer.GetProperty("text").GetString()!;

        Assert.StartsWith("За ", text);
        Assert.Contains("зароблено", text);
        Assert.DoesNotContain("заработано", text);
        Assert.DoesNotMatch(RussianOnly, text);

        var report = await Read(await client.GetAsync(
            $"/shifter/v1/assistant/report?from={monthFrom:yyyy-MM-dd}&to={Day}&lang=uk", ct));

        Assert.Contains(
            report.GetProperty("stats").EnumerateArray().Select(stat => stat.GetProperty("label").GetString()),
            label => label == "Зароблено");

        foreach (var paragraph in report.GetProperty("paragraphs").EnumerateArray().Select(row => row.GetString()!)
                     .Append(report.GetProperty("summary").GetString()!))
            Assert.DoesNotMatch(RussianOnly, paragraph);

        var raise = Assert.Single((await Read(await client.GetAsync("/shifter/v1/assistant/raise?lang=uk", ct))).EnumerateArray());
        var points = raise.GetProperty("points").EnumerateArray().Select(point => point.GetString()!).ToArray();

        Assert.Contains(points, point => point.StartsWith("ставка не змінювалася"));
        Assert.DoesNotContain(points, point => point.Contains("ставка не менялась"));
        Assert.DoesNotContain("Здравствуйте", raise.ToString());
    }

    [Fact]
    public async Task A_question_about_shifts_in_ukrainian_gets_the_same_answer_as_in_russian()
    {
        var (client, _) = await api.SignInAsync("assistantsame");
        var ct = TestContext.Current.CancellationToken;

        await WorkedDayAsync(client);

        var monthFrom = new DateOnly(Today.Year, Today.Month, 1);

        async Task<string> AskAsync(string text, string lang)
            => (await Read(await client.PostAsJsonAsync("/shifter/v1/assistant/ask", new
            {
                text,
                from = monthFrom,
                to = Today,
                today = Today,
                lang,
            }, ct))).GetProperty("text").GetString()!;

        var ru = await AskAsync("Сколько смен в этом месяце?", "ru");
        var uk = await AskAsync("Скільки змін цього місяця?", "uk");

        Assert.StartsWith("Смен за", ru);
        Assert.StartsWith("Змін за", uk);

        // The same figures, in the same order.
        static string Figures(string text) => string.Concat(text.Where(char.IsDigit));

        Assert.Equal(Figures(ru), Figures(uk));
    }

    // ==== Refusals with a code ====

    [Fact]
    public async Task A_taken_login_is_refused_with_a_code()
    {
        var (_, login) = await api.SignInAsync("takenlogin");
        var anonymous = api.CreateClient();

        var refused = await anonymous.PostAsJsonAsync(
            "/shifter/v1/auth/user/register",
            new { login, password = "Integration1@x", first_name = "Тест", last_name = "" },
            TestContext.Current.CancellationToken);
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("auth.login_taken", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_place_still_in_use_is_refused_with_a_code_and_the_number_of_shifts()
    {
        var (client, _) = await api.SignInAsync("placeinuse");
        var ct = TestContext.Current.CancellationToken;

        var shift = await WorkedDayAsync(client);
        var place = shift.GetProperty("location_id").GetInt32();

        var refused = await client.DeleteAsync($"/shifter/v1/locations/{place}", ct);
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>(ct);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("location.in_use", body.GetProperty("code").GetString());
        Assert.Equal(1, body.GetProperty("count").GetInt32());
    }

    // ==== The pieces ====

    /// <summary>What the model answers in each language: the prompt says which one it is asked for.</summary>
    private static readonly Dictionary<string, string> Words = new()
    {
        ["ru"] = "Месяц идёт ровно.",
        ["uk"] = "Місяць іде рівно.",
    };

    /// <summary>The model, counted, answering in the language its prompt asks for; nothing else is reachable.</summary>
    private sealed class Model : IHttpClientFactory
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(Model model) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                if (request.RequestUri!.Host != ModelHost) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

                Interlocked.Increment(ref model._calls);

                var prompt = Prompt(await request.Content!.ReadAsStringAsync(ct));
                var body = prompt.Contains("Пиши українською") ? Words["uk"] : Words["ru"];
                var text = JsonSerializer.Serialize(new { body, tip = "—", mood = "🙂" });

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        candidates = new[] { new { content = new { parts = new[] { new { text } } } } },
                    }),
                };
            }
        }
    }

    private static string Prompt(string sent)
    {
        using var document = JsonDocument.Parse(sent);

        return document.RootElement
            .GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!;
    }

    /// <summary>The same application with the model's key set and the model replaced.</summary>
    private (WebApplicationFactory<Program> Host, Model Model) Keyed()
    {
        var model = new Model();

        var host = api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Brief:ApiKey", "a-key-nobody-honours");
            builder.ConfigureTestServices(services => services.AddSingleton<IHttpClientFactory>(model));
        });

        return (host, model);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>A place, a shift at it, and today worked; the shift comes back.</summary>
    private static async Task<JsonElement> WorkedDayAsync(HttpClient client)
    {
        var place = await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name = "Бар",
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
            name = "Вечір",
            symbol = (string?)null,
            location_id = place.GetProperty("id").GetInt32(),
            start_time = "18:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 400m,
            break_minutes = 0,
        }));

        await WorkAsync(client, shift, Today);

        return shift;
    }

    private static async Task WorkAsync(HttpClient client, JsonElement shift, DateOnly day)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{day:yyyy-MM-dd}", new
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
