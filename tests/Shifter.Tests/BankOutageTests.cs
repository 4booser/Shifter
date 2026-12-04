using System.Diagnostics;
using System.Net;
using System.Text;

using Shifter.Application.Features.Money;

using Xunit;

namespace Shifter.Tests;

/// <summary>A bank that does not answer is waited on once, not by everybody in turn.</summary>
public class BankOutageTests
{
    /// <summary>A clock the test moves by hand.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A bank whose every request either hangs until cancelled, fails at once, waits to be let go, or answers.</summary>
    private sealed class Bank : IHttpClientFactory
    {
        public int Asked;

        public string Mode = "answer";

        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Body = "[]";

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(Bank bank) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                Interlocked.Increment(ref bank.Asked);

                switch (bank.Mode)
                {
                    case "hang":
                        await Task.Delay(Timeout.Infinite, ct);
                        break;
                    case "fail":
                        throw new HttpRequestException("Connection refused");
                    case "held":
                        await bank.Release.Task.WaitAsync(ct);
                        break;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(bank.Body, Encoding.UTF8, "application/json"),
                };
            }
        }
    }

    [Fact]
    public async Task A_bank_that_hangs_is_waited_on_only_as_long_as_the_caller_allows()
    {
        var bank = new Bank { Mode = "hang" };
        var client = new NbuRateClient(bank, new Clock());

        using var budget = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.RatesAsync(["PLN"], new DateOnly(2026, 11, 20), budget.Token));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"waited {watch.Elapsed}");
    }

    [Fact]
    public async Task A_bank_that_failed_is_left_alone_for_a_while_and_asked_again_after()
    {
        var bank = new Bank { Mode = "fail" };
        var clock = new Clock();
        var client = new NbuRateClient(bank, clock);
        var day = new DateOnly(2026, 11, 20);

        var first = await client.RatesAsync(["PLN"], day, CancellationToken.None);

        Assert.False(first.Reached);
        Assert.True(client.IsDown);
        Assert.Equal(1, bank.Asked);

        // Up again, but nobody finds out for the rest of the pause: not
        // asking is the point.
        bank.Mode = "answer";
        bank.Body = """[{"cc":"PLN","rate":11.3285}]""";

        clock.Now += NbuRateClient.Rest - TimeSpan.FromSeconds(1);

        var during = await client.RatesAsync(["PLN"], day, CancellationToken.None);

        Assert.False(during.Reached);
        Assert.Equal(1, bank.Asked);

        clock.Now += TimeSpan.FromSeconds(2);

        var after = await client.RatesAsync(["PLN"], day, CancellationToken.None);

        Assert.True(after.Reached);
        Assert.Equal(11.3285m, after.Found["PLN"]);
        Assert.Equal(2, bank.Asked);
    }

    [Fact]
    public async Task A_day_without_a_list_is_an_answer_and_not_a_failure()
    {
        // The weekend: the bank answers with nothing, and walking back a day
        // is exactly right. It is not down.
        var bank = new Bank { Body = "[]" };
        var client = new NbuRateClient(bank, new Clock());

        var answer = await client.RatesAsync(["PLN"], new DateOnly(2026, 11, 22), CancellationToken.None);

        Assert.True(answer.Reached);
        Assert.False(answer.Published);
        Assert.False(client.IsDown);
    }

    [Fact]
    public async Task A_server_error_is_a_failure()
    {
        var client = new NbuRateClient(new Refusing(), new Clock());

        var answer = await client.RatesAsync(["PLN"], new DateOnly(2026, 11, 20), CancellationToken.None);

        Assert.False(answer.Reached);
        Assert.True(client.IsDown);
    }

    private sealed class Refusing : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler());

        private sealed class Handler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        }
    }

    [Fact]
    public async Task After_the_second_bank_fails_the_next_callers_do_not_ask_it_again_for_a_while()
    {
        var bank = new Bank { Mode = "fail" };
        var clock = new Clock();
        var market = new MonoRateClient(bank, clock);

        Assert.Empty(await market.QuotesAsync(CancellationToken.None));
        Assert.Equal(1, bank.Asked);

        var watch = Stopwatch.StartNew();

        for (var i = 0; i < 5; i++) await market.QuotesAsync(CancellationToken.None);

        Assert.Equal(1, bank.Asked);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"waited {watch.Elapsed}");

        // After the pause it is worth one more try.
        bank.Mode = "answer";
        bank.Body = """[{"currencyCodeA":985,"currencyCodeB":980,"date":1787950873,"rateCross":11.02}]""";
        clock.Now += MonoRateClient.Backoff + TimeSpan.FromSeconds(1);

        var quotes = await market.QuotesAsync(CancellationToken.None);

        Assert.Equal(2, bank.Asked);
        Assert.Equal(11.02m, quotes["PLN"].Buy);
    }

    [Fact]
    public async Task While_one_caller_waits_on_the_second_bank_the_others_do_not_queue_behind_it()
    {
        var bank = new Bank { Mode = "held" };
        var market = new MonoRateClient(bank, new Clock());

        var first = market.QuotesAsync(CancellationToken.None);

        // The first call is inside, waiting on the bank.
        while (Volatile.Read(ref bank.Asked) == 0) await Task.Delay(10, TestContext.Current.CancellationToken);

        var watch = Stopwatch.StartNew();
        var others = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => market.QuotesAsync(CancellationToken.None)));

        Assert.All(others, Assert.Empty);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"waited {watch.Elapsed}");
        Assert.Equal(1, bank.Asked);
        Assert.False(first.IsCompleted);

        bank.Release.SetResult();

        await first;
    }
}
