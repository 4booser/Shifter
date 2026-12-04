using System.Globalization;
using System.Text.Json;

using Serilog;

namespace Shifter.Application.Features.Money;

/// <summary>The National Bank's published rates.</summary>
/// <remarks>One for the whole application, because it remembers that the bank is not answering: everybody asks the same
/// bank, and a refusal remembered per request is no memory at all.</remarks>
public sealed class NbuRateClient
{
    /// <summary>How long the bank is left alone after it failed to answer.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromMinutes(5);

    private readonly IHttpClientFactory _http;
    private readonly TimeProvider _time;

    /// <summary>Until when the bank is taken to be down, in ticks of the clock; zero when it is not.</summary>
    private long _downUntil;

    public NbuRateClient(IHttpClientFactory http, TimeProvider? time = null)
    {
        _http = http;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>What one day's question came back with.</summary>
    /// <param name="Found">Hryvnia per unit for each code the bank quoted that day.</param>
    /// <param name="Published">Whether the bank published a list for the day at all.</param>
    /// <param name="Reached">Whether the bank answered. A day with no list is an answer; a connection that hangs, a
    /// failure to connect and a server error are not.</param>
    public sealed record Answer(Dictionary<string, decimal> Found, bool Published, bool Reached);

    /// <summary>Whether the bank failed to answer a short while ago, so that asking again now would only wait on it.</summary>
    public bool IsDown => _time.GetUtcNow().UtcTicks < Interlocked.Read(ref _downUntil);

    /// <summary>The bank did not answer: leave it alone for a while.</summary>
    public void MarkDown() => Interlocked.Exchange(ref _downUntil, _time.GetUtcNow().Add(Rest).UtcTicks);

    /// <summary>Hryvnia per unit for each code on that day, as far as the bank knows, whether the bank published a list…</summary>
    public async Task<Answer> RatesAsync(
        IEnumerable<string> codes, DateOnly date, CancellationToken ct)
    {
        var wanted = codes
            .Select(code => code.Trim().ToUpperInvariant())
            .Where(code => code.Length == 3)
            .Distinct()
            .ToArray();

        Dictionary<string, decimal> found = [];
        var published = false;

        if (wanted.Length == 0) return new Answer(found, published, Reached: true);

        // Asked again within minutes of failing, a bank that hangs hangs again,
        // and everybody with a foreign place would wait on it in turn.
        if (IsDown) return new Answer(found, published, Reached: false);

        try
        {
            using var client = _http.CreateClient();

            client.Timeout = TimeSpan.FromSeconds(15);

            var url =
                "https://bank.gov.ua/NBUStatService/v1/statdirectory/exchange"
                + $"?date={date:yyyyMMdd}&json";

            using var response = await client.GetAsync(url, ct);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("The bank refused a rate list: {Status}", (int)response.StatusCode);

                MarkDown();

                return new Answer(found, published, Reached: false);
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                published = true;

                if (!entry.TryGetProperty("cc", out var code)) continue;
                if (!entry.TryGetProperty("rate", out var rate)) continue;

                var name = code.GetString()?.ToUpperInvariant();

                if (name is null || !wanted.Contains(name)) continue;

                // The bank quotes some currencies per hundred units; the
                // response says so in r030 only indirectly, so the published
                // "rate" is taken exactly as given and never scaled.
                found[name] = rate.GetDecimal();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Whoever asked has stopped waiting; they decide what that means.
            throw;
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not reach the bank for rates on {Date}", date);

            MarkDown();

            return new Answer(found, published, Reached: false);
        }

        return new Answer(found, published, Reached: true);
    }

    /// <summary>The hryvnia itself, which the bank does not quote against itself.</summary>
    public const decimal Hryvnia = 1m;

    /// <summary>The currencies this app converts between: the hryvnia and the ones the National Bank publishes a rate for.</summary>
    /// <remarks>Only these are ever asked of the bank. A code that will never resolve would cost a walk back through a week
    /// of the bank's API on every request, so anything else is not asked about at all.</remarks>
    public static readonly string[] Known =
    [
        "UAH", "PLN", "EUR", "USD", "CZK", "GBP", "HUF", "RON", "TRY", "CAD", "CHF", "SEK", "NOK", "ILS",
        "AUD", "CNY", "DKK", "HKD", "INR", "IDR", "JPY", "KZT", "KRW", "MXN", "MDL", "NZD", "SAR", "SGD",
        "ZAR", "EGP", "AZN", "DZD", "BDT", "AMD", "DOP", "IRR", "IQD", "KGS", "LBP", "LYD", "MYR", "MAD",
        "PKR", "VND", "THB", "AED", "TND", "UZS", "TWD", "TMT", "RSD", "TJS", "GEL", "BRL",
    ];

    /// <summary>A code as stored and compared: trimmed and upper case, but never replaced by another currency.</summary>
    public static string Code(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>Whether the bank publishes a rate for this code, so it is worth asking.</summary>
    public static bool IsQuoted(string? code) => Known.Contains(Code(code));

    /// <summary>The base currency a reader asked to see totals in: one the app converts into, or the hryvnia.</summary>
    /// <remarks>For a requested base only. A place's own currency is never put through this: one the bank does not quote is
    /// a currency without a rate, not a hryvnia, and treating it as one converted it one to one.</remarks>
    public static string Normalise(string? code)
    {
        var upper = Code(code);

        return Known.Contains(upper) ? upper : "UAH";
    }

    /// <summary>The rate as a reader would check it: no padded zeros, and a full stop rather than a comma, because a comma is…</summary>
    public static string Format(decimal rate) => rate.ToString("0.####", CultureInfo.InvariantCulture);
}
