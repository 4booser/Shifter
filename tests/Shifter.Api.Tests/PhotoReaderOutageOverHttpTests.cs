using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// The service that reads photographs is somebody else's, and it is sometimes
/// down, slow or busy. That is said in a sentence, soon, and costs none of the
/// account's readings for the day: only a reading that came back counts.
/// </summary>
[Collection("api")]
public sealed class PhotoReaderOutageOverHttpTests(Api api)
{
    private const string Unavailable = "The reader is unavailable right now. Try again in a minute.";

    [Theory]
    [InlineData("refused")]
    [InlineData("silent")]
    [InlineData("busy")]
    [InlineData("broken")]
    public async Task A_reader_that_is_not_there_is_said_to_be_so_and_costs_no_reading(string how)
    {
        var reader = new Reader();
        await using var host = Keyed(reader, dailyLimit: 2);

        var (client, _) = await api.SignInAsync("outage", host);

        await AgreeAsync(client);

        reader.Fails = how;

        // Twice the day's allowance, every one of them failed upstream.
        for (var attempt = 0; attempt < 4; attempt += 1)
        {
            var clock = Stopwatch.StartNew();
            var refused = await client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo());

            // Not 500, and not after the HTTP client's hundred seconds.
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"answered after {clock.Elapsed}");

            var said = await refused.Content.ReadFromJsonAsync<JsonElement>();

            Assert.Equal(Unavailable, said.GetProperty("message").GetString());
            Assert.Equal("reader.unavailable", said.GetProperty("code").GetString());
        }

        // The reader is back, and the day's two readings are both still there.
        reader.Fails = null;

        for (var attempt = 0; attempt < 2; attempt += 1)
        {
            var read = await client.PostAsync(
                "/shifter/v1/import/schedule", Photo(("employee", "Олена"), ("year", "2026"), ("month", "11")));

            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        // And a reading that came back is spent: the third is refused by the limit.
        var third = await client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo());

        Assert.Equal(HttpStatusCode.BadRequest, third.StatusCode);
        Assert.Equal(
            "Daily limit for reading photos reached. Tomorrow it resets.",
            (await third.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_reading_that_came_back_garbled_is_said_to_be_unavailable_and_stays_spent()
    {
        var reader = new Reader { Fails = "garbled" };
        await using var host = Keyed(reader, dailyLimit: 1);

        var (client, _) = await api.SignInAsync("garbled", host);

        await AgreeAsync(client);

        // Not 500: the shape is the reader's fault, not the photo's.
        var garbled = await client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, garbled.StatusCode);

        // But the reader did read it, and that reading is paid for: given
        // back, a reader answering nonsense would be asked without limit.
        reader.Fails = null;

        var next = await client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo());

        Assert.Equal(HttpStatusCode.BadRequest, next.StatusCode);
    }

    [Fact]
    public async Task A_rota_in_codes_comes_back_as_rows_and_a_date_far_from_the_month_does_not()
    {
        var reader = new Reader
        {
            Reading = """
                {"days":[
                  {"date":"2026-11-02","name":"Д","start":"00:00","end":"00:00"},
                  {"date":"2026-11-03","name":"Н","start":"00:00","end":"00:00"},
                  {"date":"2026-12-02","name":"Д","start":"00:00","end":"00:00"},
                  {"date":"2025-11-04","name":"Д","start":"09:00","end":"21:00"}
                ]}
                """,
        };
        await using var host = Keyed(reader, dailyLimit: 10);

        var (client, _) = await api.SignInAsync("codes", host);

        await AgreeAsync(client);

        var read = await client.PostAsync(
            "/shifter/v1/import/schedule", Photo(("employee", "Олена"), ("year", "2026"), ("month", "11")));

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        var days = (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("days").EnumerateArray().ToArray();

        Assert.Equal(["2026-11-02", "2026-11-03", "2026-12-02"], days.Select(day => day.GetProperty("date").GetString()));
        Assert.All(days, day => Assert.Equal(JsonValueKind.Null, day.GetProperty("start").ValueKind));
        Assert.Equal([false, false, true], days.Select(day => day.GetProperty("outside").GetBoolean()));
    }

    [Fact]
    public async Task The_day_s_readings_are_counted_once_for_every_process_and_outlive_a_restart()
    {
        var reader = new Reader();
        string login;

        // Two processes at once, and the account sends each of them two
        // photos together: four asked, two read.
        await using (var one = Keyed(reader, dailyLimit: 2))
        await using (var two = Keyed(reader, dailyLimit: 2))
        {
            var (client, name) = await api.SignInAsync("readcount", one);
            login = name;

            await AgreeAsync(client);

            var other = two.CreateClient();
            other.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;

            var answers = await Task.WhenAll(
                client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo()),
                client.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo()),
                other.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo()),
                other.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo()));

            Assert.Equal(2, answers.Count(answer => answer.StatusCode == HttpStatusCode.OK));
            Assert.Equal(2, answers.Count(answer => answer.StatusCode == HttpStatusCode.BadRequest));
        }

        // Counted in the table, not in a process: every host in this suite
        // shares one process, so only the table tells a count that outlives
        // a restart from one that does not.
        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

            Assert.Equal(2, await db.PhotoReadings
                .Where(reading => db.Users.Any(user => user.Id == reading.UserId && user.Login == login))
                .Select(reading => reading.Count)
                .SingleAsync());
        }

        // Both gone, a new one up: the day's two are still spent.
        await using var after = Keyed(reader, dailyLimit: 2);

        var again = after.CreateClient();
        var signedIn = await again.PostAsJsonAsync("/shifter/v1/auth/user/login", new { login, password = "Integration1@x" });

        again.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", (await signedIn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString());

        var refused = await again.PostAsync("/shifter/v1/import/receipt?today=2026-11-28", Photo());

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(
            "Daily limit for reading photos reached. Tomorrow it resets.",
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
    }

    // ==== The pieces ====

    /// <summary>The reader, which answers, or fails the way a test chose.</summary>
    private sealed class Reader : IHttpClientFactory
    {
        /// <summary>Null for an answer; otherwise how it fails.</summary>
        public string? Fails { get; set; }

        public string Reading { get; set; } = """{"days":[{"date":"2026-11-03","name":"Вечер","start":"18:00","end":"02:00"}]}""";

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(Reader reader) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                switch (reader.Fails)
                {
                    case "refused":
                        throw new HttpRequestException("Connection refused (api.example:443)");
                    case "silent":
                        // Answers long after anybody is still listening.
                        await Task.Delay(TimeSpan.FromMinutes(5), ct);
                        break;
                    case "busy":
                        return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    case "broken":
                        return new HttpResponseMessage((HttpStatusCode)529);
                    case "garbled":
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = "msg" }) };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { content = new[] { new { type = "text", text = reader.Reading } } }),
                };
            }
        }
    }

    private WebApplicationFactory<Program> Keyed(Reader reader, int dailyLimit)
        => api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Import:ApiKey", "a-key-nobody-honours");
            builder.UseSetting("Import:DailyLimit", $"{dailyLimit}");
            builder.UseSetting("Import:TimeoutSeconds", "2");
            builder.ConfigureTestServices(services => services.AddSingleton<IHttpClientFactory>(reader));
        });

    private static async Task AgreeAsync(HttpClient client)
    {
        var agreed = await client.PutAsJsonAsync("/shifter/v1/account/consents", new { photo_reading = true });

        Assert.True(agreed.IsSuccessStatusCode);
    }

    private static readonly byte[] Jpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAASABIAAD/wAARCAAGAAgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIE"
        + "AwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNk"
        + "ZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3"
        + "+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHB"
        + "CSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOk"
        + "paanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9sAQwAJCQkJCQkQCQkQFhAQEBYeFhYWFh4mHh4eHh4m"
        + "LiYmJiYmJi4uLi4uLi4uNzc3Nzc3QEBAQEBISEhISEhISEhI/9sAQwELDAwSERIfEREfSzMqM0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tL"
        + "S0tLS0tLS0tLS0tLS0tLS0tLS0tL/90ABAAB/9oADAMBAAIRAxEAPwCDSPC1tx0rpP8AhFrb2qfSO1dJTpzfLuXluMrewj7x/9k=");

    private static MultipartFormDataContent Photo(params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Jpeg);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "photo", "photo.jpg");

        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);

        return form;
    }
}
