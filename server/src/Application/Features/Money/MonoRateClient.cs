using System.Text.Json;

using Serilog;

namespace Shifter.Application.Features.Money;

/// <summary>The rate somebody will actually be given, beside the rate the state publishes.</summary>
public sealed class MonoRateClient
{
    private readonly IHttpClientFactory _http;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly TimeProvider _time;

    private Dictionary<string, Quote> _held = [];
    private DateTime _heldAt = DateTime.MinValue;
    private DateTime _failedAt = DateTime.MinValue;

    public MonoRateClient(IHttpClientFactory http, TimeProvider? time = null)
    {
        _http = http;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The bank refuses more often than this, so asking more often than this buys nothing but a rejection.</summary>
    private static readonly TimeSpan Hold = TimeSpan.FromMinutes(6);

    /// <summary>How long the bank is left alone after a call that failed.</summary>
    public static readonly TimeSpan Backoff = TimeSpan.FromMinutes(1);

    /// <summary>How long one call waits on the bank.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(4);

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>Whether there is no point asking right now: the held quotes are fresh, or the last call failed moments ago.</summary>
    private bool Resting => Now - _heldAt < Hold || Now - _failedAt < Backoff;

    /// <summary>What the bank will buy a unit of this currency for, and sell it for, in hryvnia.</summary>
    public sealed record Quote(decimal Buy, decimal Sell, DateOnly On);

    /// <summary>ISO 4217 numbers for the currencies this app converts.</summary>
    private static readonly Dictionary<int, string> Codes = new()
    {
        [840] = "USD",
        [978] = "EUR",
        [985] = "PLN",
        [826] = "GBP",
        [203] = "CZK",
        [946] = "RON",
        [944] = "AZN",
        [981] = "GEL",
        [949] = "TRY",
        [124] = "CAD",
        [756] = "CHF",
    };

    private const int Hryvnia = 980;

    /// <summary>Every quote the bank publishes against the hryvnia, or what is left over from the last successful call.</summary>
    public async Task<IReadOnlyDictionary<string, Quote>> QuotesAsync(CancellationToken ct)
    {
        if (Resting) return _held;

        // Somebody else is asking already. This is a second opinion beside the
        // rate that matters, so whoever comes now goes on with what is held
        // rather than queueing behind a call that may hang.
        if (!await _gate.WaitAsync(0, ct)) return _held;

        try
        {
            // Somebody else may have refreshed it, or failed to, a moment ago.
            if (Resting) return _held;

            using var client = _http.CreateClient();

            client.Timeout = Wait;

            using var response = await client.GetAsync("https://api.monobank.ua/bank/currency", ct);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("The bank refused its rate list: {Status}", (int)response.StatusCode);

                // Held back rather than cleared. A refusal is usually the rate
                // limit, and throwing away good numbers because of it would
                // make the second opinion vanish exactly when it is asked for
                // most. Remembered, so that nobody asks again into the refusal.
                _failedAt = Now;

                return _held;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

            Dictionary<string, Quote> found = [];

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (!entry.TryGetProperty("currencyCodeA", out var a)) continue;
                if (!entry.TryGetProperty("currencyCodeB", out var b)) continue;

                if (b.GetInt32() != Hryvnia) continue;
                if (!Codes.TryGetValue(a.GetInt32(), out var code)) continue;

                if (ReadQuote(entry) is { } quote) found[code] = quote;
            }

            if (found.Count > 0)
            {
                _held = found;
                _heldAt = Now;
            }
            else
            {
                _failedAt = Now;
            }

            return _held;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not reach the bank for its own rates");

            // A bank that hung for the whole wait would hang for the next
            // caller too, and each of them would wait it out in turn.
            _failedAt = Now;

            return _held;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>One published pair, or nothing.</summary>
    public static Quote? ReadQuote(JsonElement entry)
    {
        var buy = Read(entry, "rateBuy") ?? Read(entry, "rateCross");
        var sell = Read(entry, "rateSell") ?? Read(entry, "rateCross");

        if (buy is not decimal bought || sell is not decimal sold) return null;
        if (bought <= 0m || sold <= 0m) return null;

        var on = entry.TryGetProperty("date", out var stamp) && stamp.ValueKind == JsonValueKind.Number
            ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(stamp.GetInt64()).UtcDateTime)
            : DateOnly.FromDateTime(DateTime.UtcNow);

        return new Quote(bought, sold, on);
    }

    private static decimal? Read(JsonElement entry, string name)
        => entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : null;
}
