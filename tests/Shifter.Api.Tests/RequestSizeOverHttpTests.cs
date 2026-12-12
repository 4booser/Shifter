using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Api.Extensions;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>How much a request may carry. Asked of a real server on a real socket: the in-memory host has no connection to read from and so nothing that enforces a size, which is how a route can name one and every test of it still pass.</summary>
[Collection("api")]
public sealed class RequestSizeOverHttpTests(Api api)
{
    private const string Contract = "/shifter/v1/contract/questions";
    private const string Account = "/shifter/v1/account";

    /// <summary>The application behind a listening port of the machine's choosing.</summary>
    private WebApplicationFactory<Program> Served(Action<IWebHostBuilder>? also = null)
    {
        var host = api.WithWebHostBuilder(builder => also?.Invoke(builder));

        host.UseKestrel(0);
        host.StartServer();

        return host;
    }

    /// <summary>A body as a browser or a phone writes it: letters as themselves, in UTF-8. The serializer here would spell every Cyrillic letter out as six bytes of escape, which no client does and which triples the size being measured.</summary>
    private static StringContent AsClientsSend(object body) => new(
        JsonSerializer.Serialize(body, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
        Encoding.UTF8,
        "application/json");

    /// <summary>A JSON body with one field, padded to the byte.</summary>
    private static ByteArrayContent Sized(string field, int bytes)
    {
        string open = $"{{\"{field}\":\"";
        string body = open + new string('a', bytes - open.Length - 2) + "\"}";
        var content = new ByteArrayContent(Encoding.ASCII.GetBytes(body));

        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        Assert.Equal(bytes, content.Headers.ContentLength);

        return content;
    }

    private static async Task RefusedAsTooLargeAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

        // The same envelope as every other refusal, so a client needs no
        // special case to show it.
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(413, body.GetProperty("status").GetInt32());
        Assert.Equal("Payload Too Large", body.GetProperty("error").GetString());
    }

    /// <summary>Turned away for the bodies already on their way in: asked to come back in a moment, in the envelope every other refusal arrives in.</summary>
    private static async Task RefusedForRoomAsync(HttpResponseMessage response, string what)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.TooManyRequests,
            $"{what}: expected a refusal, got {(int)response.StatusCode}");

        Assert.Equal(TimeSpan.FromSeconds(1), response.Headers.RetryAfter?.Delta);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(429, body.GetProperty("status").GetInt32());
        Assert.Equal("Too Many Requests", body.GetProperty("error").GetString());
        Assert.Equal("rate.limited", body.GetProperty("code").GetString());
    }

    private static void LetIn(HttpResponseMessage response, string what) => Assert.True(
        response.StatusCode != HttpStatusCode.TooManyRequests,
        $"{what}: refused, and there was room for it");

    /// <summary>Asks again until the answer is the one waited for. The server counts a body when it has read the head of its request and gives the bytes back when it has finished answering, and neither is a moment a client can see.</summary>
    private static async Task<HttpResponseMessage> EventuallyAsync(
        Func<Task<HttpResponseMessage>> ask, Func<HttpResponseMessage, bool> waitedFor, CancellationToken ct)
    {
        while (true)
        {
            var answer = await ask();

            if (waitedFor(answer)) return answer;

            await Task.Delay(50, ct);
        }
    }

    /// <summary>
    /// What a form is answered that declares <paramref name="bytes"/> and
    /// sends none of them. Whatever the answer is, it was made from the
    /// declaration, since there was nothing else to make it from. It also
    /// keeps megabytes out of the question: a client still writing them at a
    /// server that has already answered may be cut off before it reads the
    /// answer, and whether it is depends on the machine the test runs on.
    /// </summary>
    private static async Task<string> AnswerToFormDeclaringAsync(
        HttpClient client, string path, long bytes, CancellationToken ct)
    {
        Uri server = client.BaseAddress!;

        using var socket = new TcpClient();

        await socket.ConnectAsync(server.Host, server.Port, ct);

        string head =
            $"POST {path} HTTP/1.1\r\n" +
            $"Host: {server.Authority}\r\n" +
            $"Authorization: {client.DefaultRequestHeaders.Authorization}\r\n" +
            "Content-Type: multipart/form-data; boundary=form\r\n" +
            $"Content-Length: {bytes}\r\n" +
            "Connection: close\r\n" +
            "\r\n";

        var stream = socket.GetStream();

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);

        using var reader = new StreamReader(stream, Encoding.UTF8);

        return await reader.ReadToEndAsync(ct);
    }

    /// <summary>A request whose head has arrived and whose body has not finished: what the server holds while somebody uploads.</summary>
    private sealed class Unfinished(TcpClient socket, byte[] rest) : IDisposable
    {
        /// <summary>Sends what was held back and reads the first line of the answer.</summary>
        public async Task<string> FinishAsync(CancellationToken ct)
        {
            var stream = socket.GetStream();

            await stream.WriteAsync(rest, ct);

            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

            return await reader.ReadLineAsync(ct) ?? string.Empty;
        }

        public void Dispose() => socket.Dispose();
    }

    /// <summary>Begins a change to the account as <paramref name="client"/> and stops part of the way through its body.</summary>
    /// <remarks>Begun again if it is turned away for room on arrival. Signing in posts JSON without a declared length, which counts as the most its route takes until the request is over, and the server gives those bytes back a moment after the client has its answer: a request that arrives in that moment finds them still set aside.</remarks>
    private static async Task<Unfinished> BeginAsync(
        HttpClient client, string framing, byte[] sent, byte[] rest, CancellationToken ct)
    {
        Uri server = client.BaseAddress!;

        string head =
            $"PUT {Account} HTTP/1.1\r\n" +
            $"Host: {server.Authority}\r\n" +
            $"Authorization: {client.DefaultRequestHeaders.Authorization}\r\n" +
            "Content-Type: application/json\r\n" +
            $"{framing}\r\n" +
            "\r\n";

        while (true)
        {
            var socket = new TcpClient();

            await socket.ConnectAsync(server.Host, server.Port, ct);

            var stream = socket.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
            await stream.WriteAsync(sent, ct);

            // A refusal comes at once; a body being waited for gets nothing.
            await Task.Delay(300, ct);

            if (socket.Available == 0) return new Unfinished(socket, rest);

            socket.Dispose();
        }
    }

    [Fact]
    public async Task A_contract_of_the_longest_length_read_is_answered()
    {
        using var host = Served();
        var (client, _) = await api.SignInAsync("contract-long", host);

        // Two hundred thousand characters of Cyrillic with the line breaks a
        // contract has, which is the most the clients send.
        string line = string.Concat(Enumerable.Repeat("Работник получает ставку за час. ", 3)) + "\n";
        string text = string.Concat(Enumerable.Repeat(line, 200_000 / line.Length + 1))[..200_000];

        var body = AsClientsSend(new { text });

        // Most of the way to what the route takes, so the size it names is
        // not one that leaves a long contract no room.
        Assert.InRange(body.Headers.ContentLength ?? 0, 340_000, 450_000);

        var response = await client.PostAsync(Contract, body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("read").GetBoolean());
    }

    [Fact]
    public async Task A_contract_larger_than_its_route_takes_is_refused()
    {
        using var host = Served();
        var (client, _) = await api.SignInAsync("contract-large", host);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Contract, Sized("text", 450_000))).StatusCode);

        await RefusedAsTooLargeAsync(await client.PostAsync(Contract, Sized("text", 450_001)));
    }

    [Fact]
    public async Task A_body_too_large_is_refused_by_the_length_it_declares_and_never_read()
    {
        using var host = Served();
        var (client, _) = await api.SignInAsync("contract-head", host);
        Uri server = client.BaseAddress!;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        // A server that waited for the body would wait for ever: none is sent.
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        using var socket = new TcpClient();

        await socket.ConnectAsync(server.Host, server.Port, timeout.Token);

        var stream = socket.GetStream();
        string head =
            $"POST {Contract} HTTP/1.1\r\n" +
            $"Host: {server.Authority}\r\n" +
            $"Authorization: {client.DefaultRequestHeaders.Authorization}\r\n" +
            "Content-Type: application/json\r\n" +
            "Content-Length: 29000000\r\n" +
            "\r\n";

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token);

        using var reader = new StreamReader(stream, Encoding.ASCII);

        Assert.Equal("HTTP/1.1 413 Payload Too Large", await reader.ReadLineAsync(timeout.Token));
    }

    [Fact]
    public async Task Any_other_body_is_held_to_the_general_size()
    {
        using var host = Served();
        var (client, _) = await api.SignInAsync("body-general", host);
        int most = checked((int)HardeningExtensions.BodyBytes);

        // Signed in or not: the size is settled before anybody is asked who
        // they are.
        var anonymous = host.CreateClient();

        await RefusedAsTooLargeAsync(await anonymous.PostAsync(
            "/shifter/v1/auth/user/login", Sized("login", most + 1)));

        await RefusedAsTooLargeAsync(await client.PutAsync("/shifter/v1/account", Sized("first_name", most + 1)));
        await RefusedAsTooLargeAsync(await client.PostAsync("/shifter/v1/days/bulk", Sized("mode", most + 1)));

        // At the size itself the body is read, and what comes back is the
        // handler's opinion of a name a megabyte long.
        var read = await client.PutAsync("/shifter/v1/account", Sized("first_name", most));

        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, read.StatusCode);
    }

    [Fact]
    public async Task A_listing_with_every_photograph_at_its_full_size_is_saved()
    {
        using var host = Served();
        var (client, _) = await api.SignInAsync("listing-photos", host);

        const string prefix = "data:image/jpeg;base64,";
        // As long as the budget lets it be while still decoding: base64 comes
        // in fours, and a photo that does not decode is refused as not one.
        string photo = prefix + new string('A', (GigListing.PhotoBudget - prefix.Length) / 4 * 4);

        object Listing(int photos) => new
        {
            venue = "Бар на углу",
            category = "bartender",
            photos = Enumerable.Repeat(photo, photos).ToArray(),
            title = "Бармен на вечер",
            details = new string('я', GigListing.DetailsMax),
            date = "2026-12-20",
            start = "18:00",
            end = "23:00",
            pay_amount = 30m,
            pay_period = "hour",
            city = "Warszawa",
            slots = 1,
        };

        var full = JsonContent.Create(Listing(GigListing.MaxPhotos));

        await full.LoadIntoBufferAsync();

        // More than a request may carry anywhere else, which is why the route
        // names a size of its own.
        Assert.True(full.Headers.ContentLength > HardeningExtensions.BodyBytes);

        var created = await client.PostAsync("/shifter/v1/gigs", full);

        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());

        int id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();

        var changed = await client.PutAsJsonAsync($"/shifter/v1/gigs/{id}", Listing(GigListing.MaxPhotos));

        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());

        // A photograph more than the board takes is more than the route does.
        // Asked before it is sent, as a client may: the answer is to the
        // length, and the megabyte and a half stays where it is.
        var over = new HttpRequestMessage(HttpMethod.Post, "/shifter/v1/gigs")
        {
            Content = JsonContent.Create(Listing(GigListing.MaxPhotos + 1)),
        };

        over.Headers.ExpectContinue = true;

        await RefusedAsTooLargeAsync(await client.SendAsync(over));
    }

    [Fact]
    public async Task A_file_is_taken_at_the_size_its_own_route_names()
    {
        using var host = Served();
        var (client, _) = await api.SignInAsync("file-sizes", host);

        MultipartFormDataContent File(int bytes)
        {
            const string header = "date,hours,earned\n";
            const string row = "2026-01-05,8,1200\n";
            var csv = new StringBuilder(header);

            while (csv.Length + row.Length <= bytes) csv.Append(row);

            var file = new ByteArrayContent(Encoding.ASCII.GetBytes(csv.ToString()));

            file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");

            return new MultipartFormDataContent { { file, "file", "history.csv" } };
        }

        // Three megabytes: three times the general size, inside this route's.
        var taken = await client.PostAsync("/shifter/v1/import/csv/preview", File(3 * 1024 * 1024));

        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);

        // Past its own size a file is not read either. A form that could not
        // be read reaches the handler as no file at all, and the handler says
        // what a file may weigh, which is the more useful thing to be told.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        string heavy = await AnswerToFormDeclaringAsync(
            client, "/shifter/v1/import/csv/preview", 5 * 1024 * 1024, timeout.Token);

        Assert.StartsWith("HTTP/1.1 400 ", heavy);
        Assert.Contains("under 4 MB", heavy);
    }

    /// <summary>A photograph is answered the same way, on both of the routes that take one.</summary>
    [Theory]
    [InlineData("/shifter/v1/import/receipt")]
    [InlineData("/shifter/v1/import/schedule")]
    public async Task A_photograph_past_the_size_of_its_route_is_told_what_a_photograph_may_weigh(string path)
    {
        // A key, so the routes are switched on. Nothing here gets as far as
        // using it.
        using var host = Served(builder => builder.UseSetting("Import:ApiKey", "a-key-nothing-is-asked-with"));
        var (client, _) = await api.SignInAsync("photo-heavy", host);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        string heavy = await AnswerToFormDeclaringAsync(client, path, 8 * 1024 * 1024 + 2048, timeout.Token);

        Assert.StartsWith("HTTP/1.1 400 ", heavy);
        Assert.Contains("under 8 MB", heavy);
    }

    // ==== How much may be arriving at once ====

    /// <summary>A size on a route is what one request may cost. Several at the same moment cost their sum, so that is counted too: each caller has a share, and all of them together a whole.</summary>
    [Fact]
    public async Task Bodies_arriving_at_one_moment_are_held_to_a_share_for_each_caller_and_a_whole_for_everybody()
    {
        // Numbers one unfinished request can fill.
        using var host = Served(builder =>
        {
            builder.UseSetting("RateLimits:BodyBytesPerClient", "200000");
            builder.UseSetting("RateLimits:BodyBytesAtOnce", "300000");

            // An upload held half-sent for as long as this takes, which the
            // pace a counted body is held to would otherwise cut off.
            builder.UseSetting("RateLimits:BodyBytesPerSecond", "1");
        });

        var (first, _) = await api.SignInAsync("arriving-one", host);
        var (second, _) = await api.SignInAsync("arriving-two", host);
        int counted = checked((int)BodyBudget.CountedFrom);

        Task<HttpResponseMessage> ChangeAsync(HttpClient client, int bytes) =>
            client.PutAsync(Account, Sized("first_name", bytes));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        // The whole of the first caller's share, half of it sent. Half is
        // also enough to keep the server from deciding the upload has stalled.
        byte[] body = await Sized("first_name", 200_000).ReadAsByteArrayAsync(timeout.Token);

        using var upload = await BeginAsync(
            first, "Content-Length: 200000", body[..100_000], body[100_000..], timeout.Token);

        // Nothing more of any size that counts, for as long as that lasts.
        await RefusedForRoomAsync(
            await EventuallyAsync(
                () => ChangeAsync(first, counted + 1),
                answer => answer.StatusCode == HttpStatusCode.TooManyRequests,
                timeout.Token),
            "a second body from the caller whose share is taken");

        // What nearly every request is — a few kilobytes — is not counted at
        // all, and is never turned away for somebody's upload, the caller's
        // own included.
        LetIn(await ChangeAsync(first, counted), "a body small enough not to count");

        // Somebody else has a share of their own, as far as the whole has
        // room: a hundred thousand bytes of it are left.
        LetIn(await ChangeAsync(second, 100_000), "another caller's body that fits what is left");

        await RefusedForRoomAsync(
            await ChangeAsync(second, 100_001), "another caller's body larger than what is left");

        // Signed in or not. Nobody at all is counted by the address they
        // call from, and against the same whole.
        await RefusedForRoomAsync(
            await host.CreateClient().PostAsync("/shifter/v1/auth/user/login", Sized("login", 100_001)),
            "a body larger than what is left, from nobody in particular");

        // The upload finishes, and its bytes are there to be had again.
        string answered = await upload.FinishAsync(timeout.Token);

        Assert.StartsWith("HTTP/1.1 ", answered);
        Assert.DoesNotContain(" 429", answered);

        LetIn(
            await EventuallyAsync(
                () => ChangeAsync(first, 200_000),
                answer => answer.StatusCode != HttpStatusCode.TooManyRequests,
                timeout.Token),
            "the same caller once the upload is over");
    }

    /// <summary>A share is held while its body arrives. A body that stops arriving is cut off at a pace any network keeps and gives its share back, instead of holding it for as long as the server's general floor for a body would allow, which is hours.</summary>
    [Fact]
    public async Task A_body_that_stops_arriving_gives_its_share_back()
    {
        // The whole room is one body, and the pace is high enough that a
        // stalled one is cut off as soon as the grace period is over.
        using var host = Served(builder =>
        {
            builder.UseSetting("RateLimits:BodyBytesPerClient", "200000");
            builder.UseSetting("RateLimits:BodyBytesAtOnce", "200000");
            builder.UseSetting("RateLimits:BodyBytesPerSecond", "50000");
        });

        var (first, _) = await api.SignInAsync("stalled-one", host);
        var (second, _) = await api.SignInAsync("stalled-two", host);

        Task<HttpResponseMessage> ChangeAsync() => second.PutAsync(Account, Sized("first_name", 100_000));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        timeout.CancelAfter(BodyBudget.PaceGrace + TimeSpan.FromSeconds(30));

        byte[] body = await Sized("first_name", 200_000).ReadAsByteArrayAsync(timeout.Token);

        // A tenth of it, and then nothing.
        using var stalled = await BeginAsync(
            first, "Content-Length: 200000", body[..20_000], body[20_000..], timeout.Token);

        await RefusedForRoomAsync(
            await EventuallyAsync(
                ChangeAsync,
                answer => answer.StatusCode == HttpStatusCode.TooManyRequests,
                timeout.Token),
            "another caller's body while the stalled one holds the whole");

        LetIn(
            await EventuallyAsync(
                ChangeAsync,
                answer => answer.StatusCode != HttpStatusCode.TooManyRequests,
                timeout.Token),
            "another caller's body once the stalled one is cut off");
    }

    /// <summary>A body need not say how long it is. One that does not may turn out as long as its route takes, so that is what it is counted as.</summary>
    [Fact]
    public async Task A_body_that_does_not_say_how_long_it_is_counts_for_the_most_its_route_takes()
    {
        int most = checked((int)HardeningExtensions.BodyBytes);

        // A share of exactly one such body, and a whole of that and a half.
        using var host = Served(builder =>
        {
            builder.UseSetting("RateLimits:BodyBytesPerClient", $"{most}");
            builder.UseSetting("RateLimits:BodyBytesAtOnce", $"{most + most / 2}");

            // An upload held half-sent for as long as this takes, which the
            // pace a counted body is held to would otherwise cut off.
            builder.UseSetting("RateLimits:BodyBytesPerSecond", "1");
        });

        var (first, _) = await api.SignInAsync("unsized-one", host);
        var (second, _) = await api.SignInAsync("unsized-two", host);
        int counted = checked((int)BodyBudget.CountedFrom);

        Task<HttpResponseMessage> ChangeAsync(HttpClient client, int bytes) =>
            client.PutAsync(Account, Sized("first_name", bytes));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        // Two thousand bytes in two pieces, the second one held back.
        byte[] body = await Sized("first_name", 2_000).ReadAsByteArrayAsync(timeout.Token);

        byte[] Piece(byte[] bytes) =>
        [
            .. Encoding.ASCII.GetBytes($"{bytes.Length:x}\r\n"),
            .. bytes,
            .. "\r\n"u8,
        ];

        using var upload = await BeginAsync(
            first,
            "Transfer-Encoding: chunked",
            Piece(body[..1_000]),
            [.. Piece(body[1_000..]), .. "0\r\n\r\n"u8],
            timeout.Token);

        // Two thousand bytes would not be counted at all. Unsized, they are
        // the whole of the caller's share.
        await RefusedForRoomAsync(
            await EventuallyAsync(
                () => ChangeAsync(first, counted + 1),
                answer => answer.StatusCode == HttpStatusCode.TooManyRequests,
                timeout.Token),
            "a second body from the caller whose share is taken");

        // And two thirds of the whole.
        LetIn(await ChangeAsync(second, most / 2), "another caller's body that fits what is left");

        await RefusedForRoomAsync(
            await ChangeAsync(second, most / 2 + 1), "another caller's body larger than what is left");

        string answered = await upload.FinishAsync(timeout.Token);

        Assert.StartsWith("HTTP/1.1 ", answered);
        Assert.DoesNotContain(" 429", answered);

        LetIn(
            await EventuallyAsync(
                () => ChangeAsync(first, most),
                answer => answer.StatusCode != HttpStatusCode.TooManyRequests,
                timeout.Token),
            "the same caller once the upload is over");
    }

    /// <summary>The numbers a deployment runs with leave room for the largest thing any route takes, twice over at once. A route that took more than one caller may have arriving would answer every such request with a refusal.</summary>
    [Fact]
    public async Task The_largest_body_any_route_takes_fits_the_shipped_room_twice_at_once()
    {
        await using var host = api.WithShippedLimits();

        long largest = host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(endpoint => endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize
                ?? HardeningExtensions.BodyBytes)
            .Max();

        // A photograph, as things stand. Read from the routes, so one that
        // comes to take more is measured here without anybody remembering to.
        Assert.Equal(8 * 1024 * 1024 + 1024, largest);

        var room = host.Services.GetRequiredService<BodyBudget>();

        using IDisposable? one = room.Take("somebody", largest);
        using IDisposable? two = room.Take("somebody else", largest);

        Assert.NotNull(one);
        Assert.NotNull(two);

        // For one caller that is a photograph and a listing beside it, not
        // two photographs.
        using IDisposable? beside = room.Take("somebody", 1_400_000);

        Assert.NotNull(beside);
        Assert.Null(room.Take("somebody", largest));
    }
}
