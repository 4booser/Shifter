using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shifter.Application.Common.Exceptions;

namespace Shifter.Application.Features.Import;

/// <summary>Sends the photographed rota to the model and returns the rows it read.</summary>
public sealed class PhotoImportService
{
    private static readonly ConcurrentDictionary<string, int> Spent = new();

    private readonly ImportOptions _options;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<PhotoImportService> _logger;

    public PhotoImportService(
        IOptions<ImportOptions> options,
        IHttpClientFactory http,
        ILogger<PhotoImportService> logger)
    {
        _options = options.Value;
        _http = http;
        _logger = logger;
    }

    public bool Enabled => _options.Enabled;

    public async Task<ParsedShiftDto[]> ReadAsync(
        int userId,
        byte[] image,
        string employee,
        int year,
        int month,
        CancellationToken ct)
    {
        var photo = Picture(image);

        var payload = new
        {
            model = _options.Model,
            max_tokens = 2000,
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new
                        {
                            type = "image",
                            source = new { type = "base64", media_type = photo.MediaType, data = Convert.ToBase64String(photo.Bytes) },
                        },
                        new { type = "text", text = ScheduleParse.Prompt(employee, year, month) },
                    },
                },
            },
        };

        return ScheduleParse.FromModelText(await AskAsync(userId, payload, ct), year, month);
    }

    /// <summary>Reads a photographed receipt into the beginnings of an expense.</summary>
    public async Task<ReceiptParse.Read> ReadReceiptAsync(
        int userId,
        byte[] image,
        DateOnly today,
        CancellationToken ct)
    {
        var photo = Picture(image);

        var payload = new
        {
            model = _options.Model,
            max_tokens = 300,
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new
                        {
                            type = "image",
                            source = new { type = "base64", media_type = photo.MediaType, data = Convert.ToBase64String(photo.Bytes) },
                        },
                        new { type = "text", text = ReceiptParse.Prompt },
                    },
                },
            },
        };

        return ReceiptParse.FromModelText(await AskAsync(userId, payload, ct), today);
    }

    /// <summary>
    /// The picture as it leaves: without where it was taken, on what and when.
    /// Every photo goes through here, whichever client sent it, so one that
    /// did not clean up after its camera is cleaned up after all the same. A
    /// file that is not a picture is refused before it costs a reading.
    /// </summary>
    private static ImageMetadata.Clean Picture(byte[] image)
        => ImageMetadata.Strip(image)
            ?? throw new ValidationException("The file did not read as a JPEG, PNG, WebP or GIF picture.");

    /// <summary>What a person is told when the reader could not be had. The same words whatever the cause: none of the causes is theirs to fix.</summary>
    public const string Unavailable = "The reader is unavailable right now. Try again in a minute.";

    /// <summary>Takes today's slot, or refuses. Hands back the key the slot was taken under, for giving it back.</summary>
    private string Reserve(int userId)
    {
        var key = $"{userId}:{DateOnly.FromDateTime(DateTime.UtcNow.Date):yyyyMMdd}";

        int spent = Spent.AddOrUpdate(key, 1, (_, count) => count + 1);

        if (spent > _options.DailyLimit)
        {
            Release(key);

            throw new ValidationException("Daily limit for reading photos reached. Tomorrow it resets.");
        }

        Forget(key);

        return key;
    }

    /// <summary>Gives a slot back, under the key it was taken: a reading that never came is not one of the day's ten.</summary>
    private static void Release(string key)
        => Spent.AddOrUpdate(key, 0, (_, count) => Math.Max(0, count - 1));

    /// <summary>
    /// The call itself, which both readers make identically, under the day's count.
    /// </summary>
    /// <remarks>
    /// A slot is taken before the reader is asked, so that ten photos sent at once are not all let through, and given
    /// back whenever no reading came of it: the network failed, the reader was silent past the timeout, or it said it
    /// was busy or broken. Each of those used to cost one of the day's ten and answer 500, and ten of them in a row
    /// closed the reader for the rest of the day over nothing the person did. A reading that came back is spent,
    /// whatever was in it, and so is one the person walked away from: the reader was asked and is paid either way,
    /// and a slot handed back for a dropped connection would be a way past the limit.
    /// </remarks>
    private async Task<string> AskAsync(int userId, object payload, CancellationToken ct)
    {
        var slot = Reserve(userId);

        string body;

        try
        {
            body = await ReceiveAsync(payload, ct);
        }
        catch (UnavailableException)
        {
            Release(slot);

            throw;
        }

        return TextOf(body);
    }

    /// <summary>The reader's answer as it came, or <see cref="UnavailableException"/> where none came.</summary>
    private async Task<string> ReceiveAsync(object payload, CancellationToken ct)
    {
        using var client = _http.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");

        request.Headers.Add("x-api-key", _options.ApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        // The reader's own deadline, apart from the person's: a person who
        // goes away cancels the call, a reader that does not answer is told
        // apart from that and said to be unavailable.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);

        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds)));

        string body;
        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, deadline.Token);
            body = await response.Content.ReadAsStringAsync(deadline.Token);
        }
        catch (Exception exception)
            when (!ct.IsCancellationRequested && exception is HttpRequestException or OperationCanceledException)
        {
            _logger.LogWarning(exception, "Photo reader could not be reached");

            throw new UnavailableException(Unavailable, "reader.unavailable");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Photo reader upstream said {Status}: {Body}",
                    response.StatusCode,
                    body[..Math.Min(300, body.Length)]);

                throw new UnavailableException(Unavailable, "reader.unavailable");
            }
        }

        return body;
    }

    /// <summary>The text of a reading that came back. One in a shape nobody expected is said to be unavailable all the same, but its slot stays spent: it was read, and paid for.</summary>
    private string TextOf(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            return document.RootElement
                .GetProperty("content")
                .EnumerateArray()
                .Where(block => block.GetProperty("type").GetString() == "text")
                .Select(block => block.GetProperty("text").GetString() ?? "")
                .FirstOrDefault("");
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // An answer in a shape nobody expected is the reader's fault, not
            // the photo's, and not a reason to answer 500.
            _logger.LogWarning(exception, "Photo reader answered in an unexpected shape");

            throw new UnavailableException(Unavailable, "reader.unavailable");
        }
    }

    /// <summary>Drops every key that is not today's.</summary>
    private static void Forget(string todayKey)
    {
        string today = todayKey[(todayKey.IndexOf(':') + 1)..];

        foreach (string stale in Spent.Keys.Where(key => !key.EndsWith(today, StringComparison.Ordinal)))
            Spent.TryRemove(stale, out _);
    }
}
