using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.Services;
using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Trading a shift and handing one over: only what is still ahead changes hands, and it changes hands whole or not at all.</summary>
[Collection("api")]
public sealed class SwapsOverHttpTests(Api api)
{
    // A stretch of the calendar of its own, and every test a fortnight from
    // the next: the close job sweeps every account for the days around the
    // moment it is given, and the other suite that runs it works in the
    // winter before.
    private static readonly DateOnly Monday = new(2031, 6, 2);

    private static readonly TimeZoneInfo KyivZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd");

    /// <summary>A moment on the Kyiv wall clock, where nobody here has said they are anywhere else.</summary>
    private static DateTime Kyiv(DateOnly date, int hour, int minute = 0)
        => AppClock.ToUtc(date.ToDateTime(new TimeOnly(hour, minute)), KyivZone);

    /// <summary>A clock the test moves, so a day can go by between two requests.</summary>
    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
    }

    private (WebApplicationFactory<Program> Host, Hands Clock) HostAt(DateTime utc)
    {
        var clock = new Hands(utc);

        return (
            api.WithWebHostBuilder(builder => builder.ConfigureTestServices(
                services => services.AddSingleton(new AppClock(time: clock)))),
            clock);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>The refusal as the clients read it: the status, and the name they translate.</summary>
    private static async Task<(HttpStatusCode Status, string? Code)> RefusalAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.False(response.IsSuccessStatusCode, $"Went through: {body}");

        var code = JsonDocument.Parse(body).RootElement.TryGetProperty("code", out var named)
            && named.ValueKind == JsonValueKind.String
                ? named.GetString()
                : null;

        return (response.StatusCode, code);
    }

    private static async Task<int> TemplateAsync(HttpClient client, bool autoClock = true)
    {
        var made = await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "11:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
            auto_clock = autoClock,
        }));

        return made.GetProperty("id").GetInt32();
    }

    private static async Task PlaceAsync(
        HttpClient client, DateOnly date, int shiftId, bool worked = false, bool needsCover = false)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{Iso(date)}", new
        {
            shifts = new[]
            {
                new
                {
                    shift_id = shiftId,
                    worked,
                    needs_cover = needsCover,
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

    /// <summary>Takes every shift off a day, the way its owner does by saving it empty.</summary>
    private static async Task ClearAsync(HttpClient client, DateOnly date)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{Iso(date)}", new
        {
            shifts = Array.Empty<object>(),
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

    /// <summary>The shifts standing on a day, which is none when the day has been emptied.</summary>
    private static async Task<JsonElement[]> ShiftsOnAsync(HttpClient client, DateOnly date)
    {
        var range = await Read(await client.GetAsync($"/shifter/v1/days?from={Iso(date)}&to={Iso(date)}"));

        return range.GetProperty("days")
            .EnumerateArray()
            .SelectMany(day => day.GetProperty("shifts").EnumerateArray())
            .ToArray();
    }

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private Task<int> PlacementAsync(int shiftId)
        => WithDbAsync(db => db.DayShifts
            .Where(entry => entry.ShiftId == shiftId)
            .Select(entry => entry.Id)
            .SingleAsync(TestContext.Current.CancellationToken));

    /// <summary>How many placements of this template stand, and the version of the day they stand on.</summary>
    private Task<(int Placements, int Version)> StandingAsync(int shiftId, DateOnly date)
        => WithDbAsync(async db =>
        {
            var userId = await db.Shifts
                .Where(shift => shift.Id == shiftId)
                .Select(shift => shift.UserId)
                .SingleAsync(TestContext.Current.CancellationToken);

            return (
                await db.DayShifts.CountAsync(
                    entry => entry.ShiftId == shiftId, TestContext.Current.CancellationToken),
                await db.Days
                    .Where(day => day.UserId == userId && day.Date == date)
                    .Select(day => day.Version)
                    .SingleAsync(TestContext.Current.CancellationToken));
        });

    private async Task<int> PassAsync(DateTime utcNow)
    {
        var closer = ActivatorUtilities.CreateInstance<ShiftCloser>(api.Services);

        using var scope = api.Services.CreateScope();

        return await closer.PassAsync(
            scope.ServiceProvider.GetRequiredService<ShifterDbContext>(),
            utcNow,
            TestContext.Current.CancellationToken);
    }

    private sealed record Crew(int Team, HttpClient Owner, HttpClient Other, int OwnerShift, int OtherShift);

    /// <summary>Two people in one crew, each with a template and a planned shift.</summary>
    private async Task<Crew> CrewAsync(
        string name,
        DateOnly ownerDate,
        DateOnly? otherDate = null,
        WebApplicationFactory<Program>? host = null,
        bool autoClock = true,
        bool needsCover = false)
    {
        var (owner, _) = await api.SignInAsync($"{name}1", host);
        var (other, _) = await api.SignInAsync($"{name}2", host);

        var team = await Read(await owner.PostAsJsonAsync("/shifter/v1/teams", new { name = "Смена" }));

        await JoinAsync(other, team, "Олег");

        var ownerShift = await TemplateAsync(owner, autoClock);
        var otherShift = await TemplateAsync(other, autoClock);

        await PlaceAsync(owner, ownerDate, ownerShift, needsCover: needsCover);
        await PlaceAsync(other, otherDate ?? ownerDate, otherShift);

        return new Crew(team.GetProperty("id").GetInt32(), owner, other, ownerShift, otherShift);
    }

    private static async Task JoinAsync(HttpClient client, JsonElement team, string name)
        => await Read(await client.PostAsJsonAsync("/shifter/v1/teams/join", new
        {
            invite_code = team.GetProperty("invite_code").GetString(),
            display_name = name,
        }));

    private async Task<HttpResponseMessage> ProposeAsync(HttpClient client, int team, int mine, int theirs)
        => await client.PostAsJsonAsync($"/shifter/v1/teams/{team}/swaps", new
        {
            my_day_shift_id = await PlacementAsync(mine),
            their_day_shift_id = await PlacementAsync(theirs),
            note = (string?)null,
        });

    private async Task<int> SwapAsync(Crew crew)
        => (await Read(await ProposeAsync(crew.Owner, crew.Team, crew.OwnerShift, crew.OtherShift)))
            .GetProperty("id").GetInt32();

    private static Task<HttpResponseMessage> AcceptAsync(HttpClient client, int team, int swap)
        => client.PostAsJsonAsync($"/shifter/v1/teams/{team}/swaps/{swap}/accept", new { });

    private static async Task<string?> StatusAsync(HttpClient client, int team, int swap)
        => (await Read(await client.GetAsync($"/shifter/v1/teams/{team}/swaps")))
            .EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == swap)
            .GetProperty("status")
            .GetString();

    // ==== What may be offered ====

    [Fact]
    public async Task A_shift_already_worked_cannot_be_offered_in_a_swap()
    {
        var date = Monday;
        var crew = await CrewAsync("swapworked", date);

        // The colleague's evening is done and written down.
        await PlaceAsync(crew.Other, date, crew.OtherShift, worked: true);

        Assert.Equal(
            (HttpStatusCode.BadRequest, "swap.worked"),
            await RefusalAsync(await ProposeAsync(crew.Owner, crew.Team, crew.OwnerShift, crew.OtherShift)));

        // And from their side, giving the worked one away is refused as well.
        Assert.Equal(
            (HttpStatusCode.BadRequest, "swap.worked"),
            await RefusalAsync(await ProposeAsync(crew.Other, crew.Team, crew.OtherShift, crew.OwnerShift)));
    }

    [Fact]
    public async Task A_shift_whose_day_has_passed_cannot_be_offered_in_a_swap()
    {
        var date = Monday.AddDays(14);
        var (host, clock) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        // One shift on the day, the other three days later; neither is closed
        // by anything, so only the calendar stands between them and a swap.
        var crew = await CrewAsync("swappast", date, date.AddDays(3), host, autoClock: false);

        clock.Now = Kyiv(date.AddDays(1), 9);

        Assert.Equal(
            (HttpStatusCode.BadRequest, "swap.past"),
            await RefusalAsync(await ProposeAsync(crew.Owner, crew.Team, crew.OwnerShift, crew.OtherShift)));

        Assert.Equal(
            (HttpStatusCode.BadRequest, "swap.past"),
            await RefusalAsync(await ProposeAsync(crew.Other, crew.Team, crew.OtherShift, crew.OwnerShift)));
    }

    /// <summary>The whole answer, as somebody holding two of them side by side would compare them.</summary>
    private static async Task<string> AnswerAsync(HttpResponseMessage response)
        => $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";

    /// <summary>Puts a template on a day and says which placement that is, for somebody with more than one on their calendar.</summary>
    private async Task<int> PlacedAsync(HttpClient client, DateOnly date, int shiftId, bool worked = false)
    {
        await PlaceAsync(client, date, shiftId, worked);

        return await WithDbAsync(db => db.DayShifts
            .Where(entry => entry.ShiftId == shiftId && entry.Day!.Date == date)
            .Select(entry => entry.Id)
            .SingleAsync(TestContext.Current.CancellationToken));
    }

    private static async Task HideAsync(HttpClient client, int placement)
        => Assert.Equal(
            HttpStatusCode.NoContent,
            (await client.PutAsJsonAsync(
                $"/shifter/v1/teams/shifts/{placement}/visibility", new { visible = false })).StatusCode);

    [Fact]
    public async Task A_shift_that_is_not_there_for_the_caller_is_refused_one_way_whatever_the_reason()
    {
        var date = Monday.AddDays(266);
        var ahead = date.AddDays(3);
        var (host, clock) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        // The caller and a colleague, each with a shift the other can see.
        var crew = await CrewAsync("swapsame", ahead, host: host, autoClock: false);

        var team = (await Read(await crew.Owner.GetAsync("/shifter/v1/teams")))
            .EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == crew.Team);

        // A colleague who keeps three shifts from the crew: one ahead, one
        // already worked, one on a day that will have gone by.
        var (keeper, _) = await api.SignInAsync("swapsamek", host);

        await JoinAsync(keeper, team, "Ира");

        var kept = await TemplateAsync(keeper, autoClock: false);
        var hidden = await PlacedAsync(keeper, ahead, kept);
        var hiddenWorked = await PlacedAsync(keeper, ahead.AddDays(1), kept, worked: true);
        var hiddenPast = await PlacedAsync(keeper, date, kept);

        foreach (var placement in new[] { hidden, hiddenWorked, hiddenPast }) await HideAsync(keeper, placement);

        // Somebody who was in the team and is not any more, and somebody who never was.
        var (former, _) = await api.SignInAsync("swapsamef", host);
        var (stranger, _) = await api.SignInAsync("swapsames", host);

        await JoinAsync(former, team, "Гнат");

        var gone = await PlacedAsync(former, ahead, await TemplateAsync(former, autoClock: false));
        var elsewhere = await PlacedAsync(stranger, ahead, await TemplateAsync(stranger, autoClock: false));

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await former.DeleteAsync($"/shifter/v1/teams/{crew.Team}/me")).StatusCode);

        var mine = await PlacementAsync(crew.OwnerShift);
        var colleagues = await PlacementAsync(crew.OtherShift);

        // An id nothing was ever given.
        const int nowhere = int.MaxValue;

        clock.Now = Kyiv(date.AddDays(1), 9);

        Task<HttpResponseMessage> AskAsync(int give, int take) => crew.Owner.PostAsJsonAsync(
            $"/shifter/v1/teams/{crew.Team}/swaps",
            new { my_day_shift_id = give, their_day_shift_id = take, note = (string?)null });

        List<string> answers = [];

        // Offered as the caller's own: only their own shift is theirs to give.
        foreach (var give in new[] { elsewhere, gone, colleagues, hidden, hiddenWorked, hiddenPast, nowhere })
            answers.Add(await AnswerAsync(await AskAsync(give, colleagues)));

        // Asked for: only a shift the rota shows them is theirs to ask for.
        foreach (var take in new[] { elsewhere, gone, hidden, hiddenWorked, hiddenPast, nowhere })
            answers.Add(await AnswerAsync(await AskAsync(mine, take)));

        // One answer for all of them, word for word: nothing in it says
        // whether there was a shift behind the number, whose, or in what state.
        Assert.Equal(
            ["404 {\"status\":404,\"error\":\"Not Found\",\"code\":\"shift.missing\",\"message\":\"That shift does not exist.\"}"],
            answers.Distinct().ToArray());

        // And the pair the caller can see goes through.
        await Read(await AskAsync(mine, colleagues));
    }

    // ==== What a yes may take ====

    [Fact]
    public async Task Agreeing_after_both_shifts_were_closed_takes_nothing_from_either_calendar()
    {
        var date = Monday.AddDays(28);
        var (host, clock) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        var crew = await CrewAsync("swapclosed", date, host: host);
        var swap = await SwapAsync(crew);

        // Nobody answered, the evening came and went, and the close job wrote
        // both shifts down as worked: eleven hours each, at a hundred.
        await PassAsync(Kyiv(date, 23));

        clock.Now = Kyiv(date, 23, 30);

        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.worked"),
            await RefusalAsync(await AcceptAsync(crew.Other, crew.Team, swap)));

        foreach (var client in new[] { crew.Owner, crew.Other })
        {
            var shift = Assert.Single(await ShiftsOnAsync(client, date));

            Assert.True(shift.GetProperty("worked").GetBoolean());
            Assert.Equal(1100m, shift.GetProperty("earned").GetDecimal());
        }

        // The offer is over rather than left to be agreed to again.
        Assert.Equal("cancelled", await StatusAsync(crew.Other, crew.Team, swap));
    }

    [Fact]
    public async Task Agreeing_to_a_swap_whose_day_has_passed_is_refused()
    {
        var date = Monday.AddDays(42);
        var (host, clock) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        var crew = await CrewAsync("swaplate", date, host: host, autoClock: false);
        var swap = await SwapAsync(crew);

        clock.Now = Kyiv(date.AddDays(1), 8);

        // Straight to the answer, without the list having had a chance to
        // call the offer off first.
        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.past"),
            await RefusalAsync(await AcceptAsync(crew.Other, crew.Team, swap)));

        Assert.Single(await ShiftsOnAsync(crew.Owner, date));
        Assert.Single(await ShiftsOnAsync(crew.Other, date));
        Assert.Equal("cancelled", await StatusAsync(crew.Owner, crew.Team, swap));
    }

    [Fact]
    public async Task An_offer_nobody_answered_is_called_off_once_its_day_has_passed()
    {
        var date = Monday.AddDays(56);
        var (host, clock) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        var crew = await CrewAsync("swapstale", date, date.AddDays(2), host, autoClock: false);
        var swap = await SwapAsync(crew);

        // On the day itself it is still there to be answered.
        clock.Now = Kyiv(date, 10);

        Assert.Equal("pending", await StatusAsync(crew.Other, crew.Team, swap));

        // The next morning the earlier of the two days is behind them, and
        // neither list offers the swap any more.
        clock.Now = Kyiv(date.AddDays(1), 0, 30);

        Assert.Equal("cancelled", await StatusAsync(crew.Other, crew.Team, swap));
        Assert.Equal("cancelled", await StatusAsync(crew.Owner, crew.Team, swap));

        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.answered"),
            await RefusalAsync(await AcceptAsync(crew.Other, crew.Team, swap)));

        Assert.Single(await ShiftsOnAsync(crew.Owner, date));
        Assert.Single(await ShiftsOnAsync(crew.Other, date.AddDays(2)));
    }

    [Fact]
    public async Task A_shift_held_by_an_offer_that_ran_out_can_be_offered_again()
    {
        var date = Monday.AddDays(154);
        var (host, clock) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        // The owner's shift is on the day, the colleague's a week later.
        var crew = await CrewAsync("swagain", date, date.AddDays(7), host, autoClock: false);
        var stale = await SwapAsync(crew);

        var later = date.AddDays(8);

        await PlaceAsync(crew.Owner, later, crew.OwnerShift);

        var laterPlacement = await WithDbAsync(db => db.DayShifts
            .Where(entry => entry.ShiftId == crew.OwnerShift && entry.Day!.Date == later)
            .Select(entry => entry.Id)
            .SingleAsync(TestContext.Current.CancellationToken));

        var theirs = await PlacementAsync(crew.OtherShift);

        Task<HttpResponseMessage> AskAgainAsync() => crew.Owner.PostAsJsonAsync(
            $"/shifter/v1/teams/{crew.Team}/swaps",
            new { my_day_shift_id = laterPlacement, their_day_shift_id = theirs, note = (string?)null });

        // While the first offer can still be answered it holds the colleague's shift.
        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.busy"),
            await RefusalAsync(await AskAgainAsync()));

        // Its own day goes by with no answer, and nobody opens a list. The
        // colleague's shift is still ahead and free to be asked for again.
        clock.Now = Kyiv(date.AddDays(1), 9);

        var fresh = (await Read(await AskAgainAsync())).GetProperty("id").GetInt32();

        Assert.Equal("cancelled", await StatusAsync(crew.Other, crew.Team, stale));
        Assert.Equal("pending", await StatusAsync(crew.Other, crew.Team, fresh));
    }

    [Fact]
    public async Task Agreeing_to_a_swap_whose_shift_has_left_the_calendar_is_refused()
    {
        var date = Monday.AddDays(168);
        var crew = await CrewAsync("swapgone", date);
        var swap = await SwapAsync(crew);

        // The one who offered thinks better of the evening and takes it off
        // their calendar; the offer still names a shift that is not there.
        await ClearAsync(crew.Owner, date);

        var before = await StandingAsync(crew.OtherShift, date);

        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.gone"),
            await RefusalAsync(await AcceptAsync(crew.Other, crew.Team, swap)));

        // Half a swap is not a swap: the shift that was to go the other way
        // stays, on a day nothing has moved.
        Assert.Single(await ShiftsOnAsync(crew.Other, date));
        Assert.Equal(before, await StandingAsync(crew.OtherShift, date));
        Assert.Equal(1, before.Placements);
        Assert.Equal("cancelled", await StatusAsync(crew.Owner, crew.Team, swap));
    }

    [Fact]
    public async Task An_offer_that_could_only_be_refused_is_gone_from_the_list_before_anybody_tries()
    {
        var date = Monday.AddDays(182);
        var (host, clock) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        var crew = await CrewAsync("swapdone", date, host: host);
        var swap = await SwapAsync(crew);

        clock.Now = Kyiv(date, 10);

        Assert.Equal("pending", await StatusAsync(crew.Other, crew.Team, swap));

        // The evening ends and the close job writes both shifts down. The day
        // itself is not over yet, so the calendar alone would still let the
        // offer stand — with a button that could only say no.
        await PassAsync(Kyiv(date, 23));

        clock.Now = Kyiv(date, 23, 30);

        Assert.Equal("cancelled", await StatusAsync(crew.Other, crew.Team, swap));
        Assert.Equal("cancelled", await StatusAsync(crew.Owner, crew.Team, swap));

        foreach (var client in new[] { crew.Owner, crew.Other })
            Assert.True(Assert.Single(await ShiftsOnAsync(client, date)).GetProperty("worked").GetBoolean());
    }

    // ==== Two answers at once ====

    [Fact]
    public async Task Several_yeses_at_once_trade_the_shifts_once()
    {
        var date = Monday.AddDays(70);
        var crew = await CrewAsync("swaptwice", date);
        var swap = await SwapAsync(crew);

        var answers = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => AcceptAsync(crew.Other, crew.Team, swap)));

        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.OK);
        Assert.Equal(7, answers.Count(answer => answer.StatusCode == HttpStatusCode.Conflict));

        Assert.Empty(await ShiftsOnAsync(crew.Owner, date));
        Assert.Empty(await ShiftsOnAsync(crew.Other, date));
        Assert.Equal("accepted", await StatusAsync(crew.Owner, crew.Team, swap));
    }

    [Fact]
    public async Task A_yes_and_a_withdrawal_at_once_leave_the_swap_one_thing_or_the_other()
    {
        var first = Monday.AddDays(84);

        for (var round = 0; round < 6; round += 1)
        {
            var date = first.AddDays(round);
            var crew = await CrewAsync($"swaprace{round}", date);
            var swap = await SwapAsync(crew);

            var answers = await Task.WhenAll(
                AcceptAsync(crew.Other, crew.Team, swap),
                crew.Owner.PostAsJsonAsync($"/shifter/v1/teams/{crew.Team}/swaps/{swap}/withdraw", new { }));

            // One of them got there first and the other was told so.
            Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.OK);
            Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.Conflict);

            var status = await StatusAsync(crew.Owner, crew.Team, swap);
            var left = (await ShiftsOnAsync(crew.Owner, date)).Length + (await ShiftsOnAsync(crew.Other, date)).Length;

            // Traded with both shifts gone, or taken back with both in place:
            // never a withdrawn swap that emptied two calendars.
            Assert.Equal(status == "accepted" ? 0 : 2, left);
            Assert.Contains(status, new[] { "accepted", "cancelled" });
        }
    }

    // ==== Handing a shift over ====

    private static async Task<int> OfferAsync(HttpClient client, int team, int placement)
        => (await Read(await client.PostAsJsonAsync($"/shifter/v1/teams/{team}/cover/{placement}", new { })))
            .GetProperty("offer_id").GetInt32();

    private static Task<HttpResponseMessage> HandOverAsync(HttpClient client, int team, int offer)
        => client.PostAsJsonAsync($"/shifter/v1/teams/{team}/cover/offers/{offer}/accept", new { });

    [Fact]
    public async Task A_shift_worked_since_it_was_offered_around_is_not_handed_over()
    {
        var date = Monday.AddDays(98);
        var crew = await CrewAsync("coverworked", date, needsCover: true);
        var offer = await OfferAsync(crew.Other, crew.Team, await PlacementAsync(crew.OwnerShift));

        // Nobody was needed after all: the owner worked it and wrote it down.
        await PlaceAsync(crew.Owner, date, crew.OwnerShift, worked: true);

        Assert.Equal(
            (HttpStatusCode.Conflict, "cover.gone"),
            await RefusalAsync(await HandOverAsync(crew.Owner, crew.Team, offer)));

        var shift = Assert.Single(await ShiftsOnAsync(crew.Owner, date));

        Assert.True(shift.GetProperty("worked").GetBoolean());
        Assert.Equal(1100m, shift.GetProperty("earned").GetDecimal());
    }

    /// <summary>The owner with a shift up for cover, and two colleagues who both offered to take it.</summary>
    private async Task<(Crew Crew, int First, int Second)> TwoOffersAsync(
        string name, DateOnly date, WebApplicationFactory<Program>? host = null)
    {
        var crew = await CrewAsync(name, date, host: host, needsCover: true);
        var (third, _) = await api.SignInAsync($"{name}3", host);

        var team = (await Read(await crew.Owner.GetAsync("/shifter/v1/teams")))
            .EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == crew.Team);

        await JoinAsync(third, team, "Ира");

        var placement = await PlacementAsync(crew.OwnerShift);

        return (
            crew,
            await OfferAsync(crew.Other, crew.Team, placement),
            await OfferAsync(third, crew.Team, placement));
    }

    private Task<CoverOffer[]> OffersAsync(int team)
        => WithDbAsync(db => db.CoverOffers
            .AsNoTracking()
            .Where(offer => offer.TeamId == team)
            .OrderBy(offer => offer.Id)
            .ToArrayAsync(TestContext.Current.CancellationToken));

    [Fact]
    public async Task Two_offers_accepted_at_once_hand_the_shift_to_one_person()
    {
        var date = Monday.AddDays(112);
        var (crew, first, second) = await TwoOffersAsync("covertwice", date);

        var answers = await Task.WhenAll(
            HandOverAsync(crew.Owner, crew.Team, first),
            HandOverAsync(crew.Owner, crew.Team, second),
            HandOverAsync(crew.Owner, crew.Team, first),
            HandOverAsync(crew.Owner, crew.Team, second));

        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.OK);

        // The rest were told it was gone, whichever way they found out.
        Assert.All(
            answers.Where(answer => answer.StatusCode != HttpStatusCode.OK),
            answer => Assert.Contains(answer.StatusCode, new[] { HttpStatusCode.Conflict, HttpStatusCode.NotFound }));

        Assert.Empty(await ShiftsOnAsync(crew.Owner, date));

        var kept = Assert.Single(await OffersAsync(crew.Team));

        Assert.NotNull(kept.AcceptedAt);
        Assert.Null(kept.DayShiftId);
    }

    // ==== A write that stops half way ====

    [Fact]
    public async Task A_swap_that_fails_half_way_leaves_both_calendars_and_the_offer_as_they_were()
    {
        var date = Monday.AddDays(126);
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var crew = await CrewAsync("swapbroken", date, host: host);
        var swap = await SwapAsync(crew);

        var ownerBefore = await StandingAsync(crew.OwnerShift, date);
        var otherBefore = await StandingAsync(crew.OtherShift, date);

        breaker.Arm("DELETE FROM \"DayShifts\"");

        var failed = await AcceptAsync(crew.Other, crew.Team, swap);

        breaker.Disarm();

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(1, breaker.Tripped);

        // Still waiting, still naming both placements; both shifts standing,
        // and neither day moved for a screen to trip over.
        var row = await WithDbAsync(db => db.ShiftSwaps
            .AsNoTracking()
            .SingleAsync(entry => entry.Id == swap, TestContext.Current.CancellationToken));

        Assert.Equal(SwapStatus.Pending, row.Status);
        Assert.NotNull(row.ProposerDayShiftId);
        Assert.NotNull(row.TargetDayShiftId);
        Assert.Equal(ownerBefore, await StandingAsync(crew.OwnerShift, date));
        Assert.Equal(otherBefore, await StandingAsync(crew.OtherShift, date));

        // And the same yes, asked again, goes through.
        await Read(await AcceptAsync(crew.Other, crew.Team, swap));

        Assert.Empty(await ShiftsOnAsync(crew.Owner, date));
        Assert.Empty(await ShiftsOnAsync(crew.Other, date));
    }

    [Fact]
    public async Task A_hand_over_that_fails_half_way_leaves_the_shift_and_every_offer_as_they_were()
    {
        var date = Monday.AddDays(140);
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var (crew, first, _) = await TwoOffersAsync("coverbroken", date, host);
        var before = await StandingAsync(crew.OwnerShift, date);

        // The last thing a hand-over does is drop the offers that lost.
        breaker.Arm("DELETE FROM \"CoverOffers\"");

        var failed = await HandOverAsync(crew.Owner, crew.Team, first);

        breaker.Disarm();

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(1, breaker.Tripped);

        var offers = await OffersAsync(crew.Team);

        Assert.Equal(2, offers.Length);
        Assert.All(offers, offer => Assert.Null(offer.AcceptedAt));
        Assert.All(offers, offer => Assert.NotNull(offer.DayShiftId));
        Assert.Equal(before, await StandingAsync(crew.OwnerShift, date));

        await Read(await HandOverAsync(crew.Owner, crew.Team, first));

        Assert.Empty(await ShiftsOnAsync(crew.Owner, date));
        Assert.Single(await OffersAsync(crew.Team));
    }

    // ==== Something else gets there in between ====

    [Fact]
    public async Task A_shift_taken_off_the_calendar_while_the_yes_is_on_its_way_is_refused_as_gone()
    {
        var date = Monday.AddDays(196);
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var crew = await CrewAsync("swapgonemid", date, host: host);
        var swap = await SwapAsync(crew);
        var theirs = await StandingAsync(crew.OtherShift, date);

        // The yes has looked at both shifts and found them standing. Before it
        // takes them, the one being given is taken off its owner's calendar.
        breaker.Before("UPDATE \"Days\"", () => ClearAsync(crew.Owner, date));

        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.gone"),
            await RefusalAsync(await AcceptAsync(crew.Other, crew.Team, swap)));

        // Nobody worked that shift, and nobody is told that somebody did. The
        // one that was to go the other way is where it was, on a day that has
        // not moved, and the offer is over.
        Assert.Equal(theirs, await StandingAsync(crew.OtherShift, date));
        Assert.Equal("cancelled", await StatusAsync(crew.Owner, crew.Team, swap));
    }

    [Fact]
    public async Task A_shift_written_down_as_worked_while_the_yes_is_on_its_way_stays_on_the_calendar()
    {
        var date = Monday.AddDays(210);
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var crew = await CrewAsync("swapworkedmid", date, host: host);
        var swap = await SwapAsync(crew);
        var theirs = await StandingAsync(crew.OtherShift, date);

        // The yes has looked at both shifts and found neither worked. Before
        // it takes them, one is written down as worked, which is what the
        // close job does by itself at the end of a day.
        breaker.Before("UPDATE \"Days\"", () => PlaceAsync(crew.Owner, date, crew.OwnerShift, worked: true));

        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.worked"),
            await RefusalAsync(await AcceptAsync(crew.Other, crew.Team, swap)));

        var worked = Assert.Single(await ShiftsOnAsync(crew.Owner, date));

        Assert.True(worked.GetProperty("worked").GetBoolean());
        Assert.Equal(1100m, worked.GetProperty("earned").GetDecimal());

        // And the shift it had already taken on the way is back where it was.
        Assert.Equal(theirs, await StandingAsync(crew.OtherShift, date));
        Assert.Equal("cancelled", await StatusAsync(crew.Owner, crew.Team, swap));
    }

    [Fact]
    public async Task Two_offers_on_one_shift_answered_together_wait_their_turn_rather_than_for_each_other()
    {
        var date = Monday.AddDays(224);
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var (crew, first, second) = await TwoOffersAsync("coverqueue", date, host);
        var before = await StandingAsync(crew.OwnerShift, date);

        Task<HttpResponseMessage>? other = null;

        // The first yes is held at its last statement, where it drops the
        // offers that lost, until the second has gone as far as it can.
        breaker.Before("DELETE FROM \"CoverOffers\"", async () =>
        {
            Task queued = breaker.Sent("UPDATE \"Days\"");

            other = HandOverAsync(crew.Owner, crew.Team, second);

            await Task.WhenAny(queued, other);
        });

        var one = await HandOverAsync(crew.Owner, crew.Team, first);
        var two = await other!;

        await Read(one);

        Assert.Equal((HttpStatusCode.Conflict, "cover.gone"), await RefusalAsync(two));

        // Each used to take its own offer first and then wait for what the
        // other was holding, and the database had to give up on one of them
        // a second later to let the other through.
        Assert.Equal(0, breaker.Deadlocks);

        // The yes that lost left nothing of its own behind: the day moved once.
        Assert.Equal((0, before.Version + 1), await StandingAsync(crew.OwnerShift, date));

        var kept = Assert.Single(await OffersAsync(crew.Team));

        Assert.Equal(first, kept.Id);
        Assert.NotNull(kept.AcceptedAt);
    }

    // ==== A write that is cut off and tried again ====

    [Fact]
    public async Task A_swap_cut_off_once_at_its_last_step_goes_through_on_the_retry_and_only_once()
    {
        var date = Monday.AddDays(238);
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var crew = await CrewAsync("swapretry", date, host: host);
        var swap = await SwapAsync(crew);

        var ownerBefore = await StandingAsync(crew.OwnerShift, date);
        var otherBefore = await StandingAsync(crew.OtherShift, date);

        // The connection goes with the answer claimed and both days moved.
        breaker.Stumble("DELETE FROM \"DayShifts\"");

        await Read(await AcceptAsync(crew.Other, crew.Team, swap));

        Assert.Equal(1, breaker.Tripped);

        // What the first attempt wrote went with it, so the second found the
        // offer still waiting and each day moved once, not twice.
        Assert.Equal((0, ownerBefore.Version + 1), await StandingAsync(crew.OwnerShift, date));
        Assert.Equal((0, otherBefore.Version + 1), await StandingAsync(crew.OtherShift, date));
        Assert.Equal("accepted", await StatusAsync(crew.Owner, crew.Team, swap));
    }

    [Fact]
    public async Task A_hand_over_cut_off_once_at_its_last_step_goes_through_on_the_retry_and_only_once()
    {
        var date = Monday.AddDays(252);
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var (crew, first, _) = await TwoOffersAsync("coverretry", date, host);
        var before = await StandingAsync(crew.OwnerShift, date);

        // The connection goes with the offer claimed and the shift deleted.
        breaker.Stumble("DELETE FROM \"CoverOffers\"");

        await Read(await HandOverAsync(crew.Owner, crew.Team, first));

        Assert.Equal(1, breaker.Tripped);
        Assert.Equal((0, before.Version + 1), await StandingAsync(crew.OwnerShift, date));

        var kept = Assert.Single(await OffersAsync(crew.Team));

        Assert.Equal(first, kept.Id);
        Assert.NotNull(kept.AcceptedAt);
    }

    // ==== What the rota says about a shift in a swap ====

    /// <summary>Whether each placement on the rota, as this person reads it, is held by a pending swap.</summary>
    private static async Task<Dictionary<int, bool>> HeldOnRotaAsync(HttpClient client, int team, DateOnly from, DateOnly to)
        => (await Read(await client.GetAsync($"/shifter/v1/teams/{team}/rota?from={Iso(from)}&to={Iso(to)}")))
            .GetProperty("entries")
            .EnumerateArray()
            .ToDictionary(
                entry => entry.GetProperty("day_shift_id").GetInt32(),
                entry => entry.GetProperty("in_swap").GetBoolean());

    private static async Task<JsonElement> TeamOfAsync(HttpClient owner, int team)
        => (await Read(await owner.GetAsync("/shifter/v1/teams")))
            .EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == team);

    [Fact]
    public async Task The_rota_tells_the_whole_crew_which_shifts_a_pending_swap_holds_and_lets_go_of_one_that_ran_out()
    {
        var date = Monday.AddDays(280);
        var (host, clock) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        var crew = await CrewAsync("swaphold", date, date.AddDays(7), host, autoClock: false);
        var (third, _) = await api.SignInAsync("swaphold3", host);

        await JoinAsync(third, await TeamOfAsync(crew.Owner, crew.Team), "Ира");

        var thirdShift = await TemplateAsync(third, autoClock: false);

        await PlaceAsync(third, date.AddDays(3), thirdShift);

        await SwapAsync(crew);

        var ownerPlacement = await PlacementAsync(crew.OwnerShift);
        var otherPlacement = await PlacementAsync(crew.OtherShift);
        var thirdPlacement = await PlacementAsync(thirdShift);

        // Somebody who is not in the swap reads it off the rota too: asking
        // for either shift would only be refused.
        var held = await HeldOnRotaAsync(third, crew.Team, date, date.AddDays(10));

        Assert.True(held[ownerPlacement]);
        Assert.True(held[otherPlacement]);
        Assert.False(held[thirdPlacement]);

        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.busy"),
            await RefusalAsync(await ProposeAsync(third, crew.Team, thirdShift, crew.OtherShift)));

        // The owner's day goes by with no answer. The colleague's shift, a
        // week on, is free again, and the rota says so before anybody opens
        // the list of swaps.
        clock.Now = Kyiv(date.AddDays(1), 9);

        held = await HeldOnRotaAsync(third, crew.Team, date, date.AddDays(10));

        Assert.False(held[otherPlacement]);

        await Read(await ProposeAsync(third, crew.Team, thirdShift, crew.OtherShift));

        Assert.True((await HeldOnRotaAsync(crew.Owner, crew.Team, date, date.AddDays(10)))[otherPlacement]);
    }

    [Fact]
    public async Task A_shift_held_by_a_swap_in_another_team_is_held_on_this_rota_too_and_the_swap_stands()
    {
        var date = Monday.AddDays(287);
        var (host, _) = HostAt(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        // The owner and Oleh trade in their crew; the owner is also in a
        // second crew with somebody neither of the two swaps with.
        var crew = await CrewAsync("swapelse", date, date.AddDays(2), host, autoClock: false);
        var (stranger, _) = await api.SignInAsync("swapelse3", host);
        var elsewhere = await Read(await stranger.PostAsJsonAsync("/shifter/v1/teams", new { name = "Бар" }));
        int second = elsewhere.GetProperty("id").GetInt32();

        await JoinAsync(crew.Owner, elsewhere, "Аня");

        var strangerShift = await TemplateAsync(stranger, autoClock: false);

        await PlaceAsync(stranger, date.AddDays(1), strangerShift);

        int swap = await SwapAsync(crew);
        var ownerPlacement = await PlacementAsync(crew.OwnerShift);

        // The second crew sees the owner's shift as taken: the server would
        // refuse a swap of it there for the swap in the first.
        var held = await HeldOnRotaAsync(stranger, second, date, date.AddDays(3));

        Assert.True(held[ownerPlacement]);
        Assert.False(held[await PlacementAsync(strangerShift)]);
        Assert.Equal(
            (HttpStatusCode.Conflict, "swap.busy"),
            await RefusalAsync(await ProposeAsync(stranger, second, strangerShift, crew.OwnerShift)));

        // Reading that rota calls off only what can no longer be agreed to:
        // the swap in the first crew is still there to be answered.
        Assert.Equal("pending", await StatusAsync(crew.Other, crew.Team, swap));
    }

    // ==== Which team a push is about ====

    /// <summary>Stands where the push service does and keeps what would have been sent.</summary>
    private sealed class Pushes : IPushNotifier
    {
        private readonly ConcurrentQueue<(string Title, string Ru, string Uk, string Url)> _sent = new();

        public Task NotifyAsync(
            int userId,
            Func<string, (string Title, string Body)> text,
            string url,
            CancellationToken ct,
            string? category = null)
        {
            _sent.Enqueue((text("ru").Title, text("ru").Body, text("uk").Body, url));

            return Task.CompletedTask;
        }

        public (string Title, string Ru, string Uk, string Url) Titled(string title)
            => _sent.Single(push => push.Title == title);
    }

    private (WebApplicationFactory<Program> Host, Pushes Pushes) HostWithPushes(DateTime utc)
    {
        var pushes = new Pushes();

        return (
            api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new AppClock(time: new Hands(utc)));
                services.AddSingleton<IPushNotifier>(pushes);
            })),
            pushes);
    }

    [Fact]
    public async Task An_offer_to_cover_names_the_team_and_opens_its_rota()
    {
        var date = Monday.AddDays(294);
        var (host, pushes) = HostWithPushes(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        var crew = await CrewAsync("covername", date, host: host, autoClock: false, needsCover: true);

        await OfferAsync(crew.Other, crew.Team, await PlacementAsync(crew.OwnerShift));

        var sent = pushes.Titled("Смену готовы забрать");

        Assert.Equal($"/schedule?team={crew.Team}", sent.Url);
        Assert.StartsWith("«Смена»: Олег берёт «Вечер»", sent.Ru);
        Assert.StartsWith("«Смена»: Олег бере «Вечер»", sent.Uk);
    }

    [Fact]
    public async Task An_offered_swap_names_the_team_and_opens_its_rota()
    {
        var date = Monday.AddDays(308);
        var (host, pushes) = HostWithPushes(Kyiv(date.AddDays(-2), 12));

        await using var _ = host;

        var crew = await CrewAsync("swapname", date, host: host, autoClock: false);

        await SwapAsync(crew);

        var sent = pushes.Titled("Предлагают обмен");

        Assert.Equal($"/schedule?team={crew.Team}", sent.Url);
        Assert.StartsWith("«Смена», ", sent.Ru);
        Assert.StartsWith("«Смена», ", sent.Uk);
    }
}
