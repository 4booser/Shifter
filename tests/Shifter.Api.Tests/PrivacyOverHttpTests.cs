using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>What one person can see of another, asked of the running server.</summary>
[Collection("api")]
public sealed class PrivacyOverHttpTests(Api api)
{
    private static string Day(int day) => $"2026-05-{day:00}";

    /// <summary>A JPEG frame header saying 320×320, because the board wants three photos of the venue and will only take…</summary>
    private const string Pixel = "data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=";

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>An owner, a joiner, and a day of paid work on the joiner's calendar.</summary>
    private async Task<(HttpClient Owner, HttpClient Crew, int Team)> CrewAsync(
        bool shareEarnings)
    {
        var (owner, _) = await api.SignInAsync("owner");
        var (crew, _) = await api.SignInAsync("crew");

        var team = await Read(await owner.PostAsJsonAsync(
            "/shifter/v1/teams", new { name = "Бар на углу" }));

        var id = team.GetProperty("id").GetInt32();
        var code = team.GetProperty("invite_code").GetString();

        (await crew.PostAsJsonAsync(
            "/shifter/v1/teams/join",
            new { invite_code = code, display_name = "Оля" })).EnsureSuccessStatusCode();

        (await crew.PatchAsJsonAsync(
            $"/shifter/v1/teams/{id}/me",
            new
            {
                display_name = "Оля",
                colour = "#1F3A5F",
                share_earnings = shareEarnings,
                private_by_default = false,
                trainee = false,
                trial_ends_on = (DateOnly?)null,
            })).EnsureSuccessStatusCode();

        var shift = await Read(await crew.PostAsJsonAsync(
            "/shifter/v1/shifts",
            new
            {
                name = "Вечер",
                symbol = (string?)null,
                location_id = (int?)null,
                start_time = "18:00",
                end_time = "02:00",
                salary_period = "hour",
                salary_amount = 250m,
                break_minutes = 0,
            }));

        (await crew.PutAsJsonAsync($"/shifter/v1/days/{Day(6)}", new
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
            tips = 7431.86m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = "мой личный текст",
        })).EnsureSuccessStatusCode();

        return (owner, crew, id);
    }

    private static async Task<JsonElement> RotaAsync(HttpClient client, int team)
        => await Read(await client.GetAsync(
            $"/shifter/v1/teams/{team}/rota?from={Day(1)}&to={Day(31)}"));

    [Fact]
    public async Task A_crew_mate_who_does_not_share_sends_no_pay_over_the_wire()
    {
        var (owner, _, team) = await CrewAsync(shareEarnings: false);

        var rota = await RotaAsync(owner, team);

        var entries = rota.GetProperty("entries").EnumerateArray().ToArray();

        Assert.NotEmpty(entries);

        // Null, and not a filtered zero: the query never selects the column
        // for somebody who has not opted in, so there is nothing in memory to
        // leak in the first place.
        foreach (var entry in entries)
            Assert.Equal(JsonValueKind.Null, entry.GetProperty("pay").ValueKind);

        foreach (var member in rota.GetProperty("members").EnumerateArray())
        {
            if (member.GetProperty("is_you").GetBoolean()) continue;

            Assert.Equal(JsonValueKind.Null, member.GetProperty("earned").ValueKind);
        }
    }

    [Fact]
    public async Task The_rota_never_carries_a_note_a_tip_or_a_rate()
    {
        // Anything added to the rota record becomes visible to a whole crew.
        // The day behind it holds a private note, tips and a rate; none of the
        // three has any business travelling.
        var (owner, _, team) = await CrewAsync(shareEarnings: true);

        var raw = await (await owner.GetAsync(
            $"/shifter/v1/teams/{team}/rota?from={Day(1)}&to={Day(31)}")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("мой личный текст", raw);
        // A figure no identifier can carry: «900» turned up inside ids once the
        // shared test database had grown far enough.
        Assert.DoesNotContain("7431.86", raw);
        Assert.DoesNotContain("7431,86", raw);
        Assert.DoesNotContain("tips", raw);
    }

    [Fact]
    public async Task A_stranger_cannot_read_a_rota_they_do_not_belong_to()
    {
        var (_, _, team) = await CrewAsync(shareEarnings: true);
        var (stranger, _) = await api.SignInAsync("stranger");

        var response = await stranger.GetAsync(
            $"/shifter/v1/teams/{team}/rota?from={Day(1)}&to={Day(31)}");

        Assert.False(response.IsSuccessStatusCode);
    }

    /// <summary>The owner is signed in and the reader is nobody: what crosses between them is what the owner typed on the roster, and nothing from the account behind it.</summary>
    [Fact]
    public async Task A_shared_roster_shows_nothing_of_the_account_that_wrote_it()
    {
        var (owner, login) = await api.SignInAsync("rosterprivacy");

        var roster = await Read(await owner.PostAsJsonAsync("/shifter/v1/rosters", new { title = "Кальянная" }));
        var id = roster.GetProperty("id").GetInt32();

        var slug = (await Read(await owner.PostAsync($"/shifter/v1/rosters/{id}/share", null)))
            .GetProperty("share_slug").GetString();

        var page = await api.CreateClient().GetStringAsync($"/r/{slug}");

        Assert.Contains("Кальянная", page);
        Assert.DoesNotContain(login, page);
        Assert.DoesNotContain("Тестов", page);
    }

    [Fact]
    public async Task A_stranger_cannot_read_a_roster_they_do_not_own()
    {
        var (owner, _) = await api.SignInAsync("rosterowner");
        var (stranger, _) = await api.SignInAsync("rosterstranger");

        var roster = await Read(await owner.PostAsJsonAsync("/shifter/v1/rosters", new { title = "Кальянная" }));
        var id = roster.GetProperty("id").GetInt32();

        var response = await stranger.GetAsync($"/shifter/v1/rosters/{id}/month/2026-11");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Somebody_who_shares_still_sees_their_own_figures()
    {
        // A rota that hid your own totals from you would be a strange thing to
        // open, and the sharing set includes you whether or not you share.
        var (_, crew, team) = await CrewAsync(shareEarnings: false);

        var rota = await RotaAsync(crew, team);

        var me = rota.GetProperty("members").EnumerateArray()
            .Single(member => member.GetProperty("is_you").GetBoolean());

        Assert.NotEqual(JsonValueKind.Null, me.GetProperty("earned").ValueKind);
    }

    [Fact]
    public async Task A_gig_reply_carries_no_contacts_until_they_are_opened()
    {
        var (venue, _) = await api.SignInAsync("venue");
        var (worker, _) = await api.SignInAsync("worker");

        var gig = await Read(await venue.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар на углу",
            category = "bartender",
            employment = "freelance",
            // The board insists on three, so a listing cannot be a line of
            // text with a phone number in it.
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен на закрытие",
            details = (string?)null,
            date = Day(20),
            start = "18:00",
            end = "02:00",
            pay_amount = 300m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            city = "Киев",
            slots = 1,
            urgent = false,
        }));

        var id = gig.GetProperty("id").GetInt32();

        // A quiet reply: asking about the shift, not applying for it.
        (await worker.PostAsJsonAsync($"/shifter/v1/gigs/{id}/respond", new
        {
            message = "Свободен",
            phone = "+380501234567",
            telegram = "@somebody",
            quiet = true,
        })).EnsureSuccessStatusCode();

        var mine = await (await venue.GetAsync("/shifter/v1/gigs/mine")).Content.ReadAsStringAsync();

        // The number was typed and then held back. It never left.
        Assert.DoesNotContain("380501234567", mine);
        Assert.DoesNotContain("@somebody", mine);
    }

    // ==== Work taken elsewhere, and who on the crew is told ====

    /// <summary>A crew of four and a venue none of them works at.</summary>
    private sealed record Outfit(
        HttpClient Owner, HttpClient Manager, HttpClient Mate, HttpClient Worker, HttpClient Venue, int Team);

    /// <summary>The one whose time away is in question, by the name the crew knows.</summary>
    private const string Worker = "Уляна";

    /// <summary>The owner, a manager, an ordinary member, and the one this is about.</summary>
    private async Task<Outfit> OutfitAsync(string name)
    {
        var (owner, _) = await api.SignInAsync($"{name}o");
        var (manager, _) = await api.SignInAsync($"{name}m");
        var (mate, _) = await api.SignInAsync($"{name}x");
        var (worker, _) = await api.SignInAsync($"{name}u");
        var (venue, _) = await api.SignInAsync($"{name}g");

        var team = await Read(await owner.PostAsJsonAsync("/shifter/v1/teams", new { name = "Бар на углу" }));
        var id = team.GetProperty("id").GetInt32();
        var code = team.GetProperty("invite_code").GetString();

        foreach (var (client, called) in new[] { (manager, "Марта"), (mate, "Хома"), (worker, Worker) })
        {
            await Read(await client.PostAsJsonAsync(
                "/shifter/v1/teams/join", new { invite_code = code, display_name = called }));
        }

        var board = await Read(await owner.GetAsync(
            $"/shifter/v1/teams/{id}/planner?from={Day(1)}&to={Day(7)}"));

        var managerId = board.GetProperty("members").EnumerateArray()
            .Single(member => member.GetProperty("display_name").GetString() == "Марта")
            .GetProperty("user_id").GetInt32();

        (await owner.PutAsJsonAsync(
            $"/shifter/v1/teams/{id}/planner/members/{managerId}/manager",
            new { is_manager = true })).EnsureSuccessStatusCode();

        return new Outfit(owner, manager, mate, worker, venue, id);
    }

    private static async Task KeepPrivateAsync(HttpClient client, int team, bool keep = true)
        => await Read(await client.PatchAsJsonAsync(
            $"/shifter/v1/teams/{team}/me", new { private_by_default = keep }));

    /// <summary>«Показывать мои подработки команде»: the person's own say over their work elsewhere.</summary>
    private static async Task ShareGigsAsync(HttpClient client, int team, bool share = true)
    {
        var saved = await Read(await client.PatchAsJsonAsync(
            $"/shifter/v1/teams/{team}/me", new { share_gigs = share }));

        Assert.Equal(share, saved.GetProperty("share_gigs").GetBoolean());
    }

    private static async Task<int> ListingAsync(
        HttpClient venue, string employment, string date, string start, string end)
        => (await Read(await venue.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар напротив",
            category = "bartender",
            employment,
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен",
            details = (string?)null,
            date,
            start,
            end,
            pay_amount = 300m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            city = "Киев",
            slots = 1,
            urgent = false,
        }))).GetProperty("id").GetInt32();

    /// <summary>Answering a listing: outright, or only asking about it.</summary>
    private static async Task ReplyAsync(HttpClient worker, int listing, bool quiet)
        => await Read(await worker.PostAsJsonAsync($"/shifter/v1/gigs/{listing}/respond", new
        {
            message = "Свободна",
            phone = "+380501234567",
            telegram = (string?)null,
            quiet,
        }));

    /// <summary>The venue picks the one reply its listing has.</summary>
    private static async Task PickAsync(HttpClient venue, int listing)
    {
        var mine = await Read(await venue.GetAsync("/shifter/v1/gigs/mine"));

        var reply = mine.EnumerateArray()
            .Single(row => row.GetProperty("gig").GetProperty("id").GetInt32() == listing)
            .GetProperty("replies").EnumerateArray().Single()
            .GetProperty("id").GetInt32();

        await Read(await venue.PostAsJsonAsync(
            $"/shifter/v1/gigs/{listing}/replies/{reply}/accept", new { }));
    }

    /// <summary>The person's own yes to a venue that picked them.</summary>
    private static async Task AgreeAsync(HttpClient worker, int listing)
        => await Read(await worker.PostAsJsonAsync($"/shifter/v1/gigs/{listing}/respond/open", new
        {
            message = (string?)null,
            phone = "+380501234567",
            telegram = (string?)null,
            quiet = false,
        }));

    /// <summary>When the rota says this person is out, as the crew reads it: the day and the hours.</summary>
    private static async Task<string[]> OutingsAsync(HttpClient reader, int team, string called)
    {
        var rota = await RotaAsync(reader, team);

        var member = rota.GetProperty("members").EnumerateArray()
            .Single(row => row.GetProperty("display_name").GetString() == called)
            .GetProperty("member_id").GetInt32();

        return rota.GetProperty("gig_outings").EnumerateArray()
            .Where(outing => outing.GetProperty("member_id").GetInt32() == member)
            .Select(outing =>
                $"{outing.GetProperty("date").GetString()} "
                + $"{outing.GetProperty("start").GetString()}–{outing.GetProperty("end").GetString()}")
            .Order()
            .ToArray();
    }

    /// <summary>The worker's outings on their own copy of the rota, each with whether only they see it.</summary>
    private static async Task<string[]> OwnOutingsAsync(HttpClient worker, int team)
        => (await RotaAsync(worker, team)).GetProperty("gig_outings").EnumerateArray()
            .Select(outing =>
                $"{outing.GetProperty("date").GetString()} "
                + $"{outing.GetProperty("start").GetString()}–{outing.GetProperty("end").GetString()}"
                + (outing.GetProperty("only_you").GetBoolean() ? " только вам" : ""))
            .Order()
            .ToArray();

    /// <summary>The piles of the asking panel a name can land in.</summary>
    private static async Task<(string[] Free, string[] Out)> WhoAsync(HttpClient planner, int team, string date)
    {
        var who = await Read(await planner.GetAsync($"/shifter/v1/teams/{team}/planner/who?date={date}"));

        string[] Names(string pile) => who.GetProperty(pile).EnumerateArray()
            .Select(row => row.GetProperty("name").GetString()!)
            .ToArray();

        return (Names("free"), Names("out"));
    }

    [Fact]
    public async Task Work_somebody_agreed_to_elsewhere_reaches_the_crew_as_hours_and_nothing_more()
    {
        var crew = await OutfitAsync("gigshown");

        await ShareGigsAsync(crew.Worker, crew.Team);

        // One night behind a bar across town, and a seat somewhere for good.
        var night = await ListingAsync(crew.Venue, "freelance", Day(19), "18:00", "02:00");
        var seat = await ListingAsync(crew.Venue, "permanent", Day(15), "12:00", "20:00");

        foreach (var listing in new[] { night, seat })
        {
            await ReplyAsync(crew.Worker, listing, quiet: false);
            await PickAsync(crew.Venue, listing);
        }

        foreach (var reader in new[] { crew.Owner, crew.Manager, crew.Mate })
        {
            Assert.Equal(
                [$"{Day(15)} 12:00–20:00", $"{Day(19)} 18:00–02:00"],
                await OutingsAsync(reader, crew.Team, Worker));

            // The hours are all a crew needs to plan around. Whether it is one
            // night or a job somewhere else is not theirs to be told.
            var raw = await (await reader.GetAsync(
                $"/shifter/v1/teams/{crew.Team}/rota?from={Day(1)}&to={Day(31)}")).Content.ReadAsStringAsync();

            Assert.DoesNotContain("employment", raw);
            Assert.DoesNotContain("permanent", raw);
            Assert.DoesNotContain("freelance", raw);
        }

        foreach (var planner in new[] { crew.Owner, crew.Manager })
        {
            var who = await WhoAsync(planner, crew.Team, Day(19));

            Assert.Contains(Worker, who.Out);
            Assert.DoesNotContain(Worker, who.Free);
        }
    }

    /// <summary>Somebody who took a night and a seat elsewhere, both agreed, with their shifts kept from the crew or not, and their gigs shown to it or not.</summary>
    private async Task<Outfit> TookGigsAsync(string name, bool keepsShifts, bool sharesGigs)
    {
        var crew = await OutfitAsync(name);

        await KeepPrivateAsync(crew.Worker, crew.Team, keepsShifts);
        await ShareGigsAsync(crew.Worker, crew.Team, sharesGigs);

        var night = await ListingAsync(crew.Venue, "freelance", Day(19), "18:00", "02:00");
        var seat = await ListingAsync(crew.Venue, "permanent", Day(15), "12:00", "20:00");

        foreach (var listing in new[] { night, seat })
        {
            await ReplyAsync(crew.Worker, listing, quiet: false);
            await PickAsync(crew.Venue, listing);
        }

        return crew;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Gigs_reach_the_crew_by_their_own_switch_whatever_is_done_with_the_shifts(
        bool keepsShifts, bool sharesGigs)
    {
        var crew = await TookGigsAsync($"gig{(keepsShifts ? 'k' : 's')}{(sharesGigs ? 'y' : 'n')}", keepsShifts, sharesGigs);

        string[] both = [$"{Day(15)} 12:00–20:00", $"{Day(19)} 18:00–02:00"];

        // The owner, a manager and an ordinary member alike.
        foreach (var reader in new[] { crew.Owner, crew.Manager, crew.Mate })
            Assert.Equal(sharesGigs ? both : [], await OutingsAsync(reader, crew.Team, Worker));

        foreach (var planner in new[] { crew.Owner, crew.Manager })
        {
            foreach (var date in new[] { Day(15), Day(19) })
            {
                var who = await WhoAsync(planner, crew.Team, date);

                // Kept back, they are not out and not missing either: a name
                // left off every pile would say as much as the pile it was
                // kept out of.
                Assert.Equal(sharesGigs, who.Out.Contains(Worker));
                Assert.Equal(!sharesGigs, who.Free.Contains(Worker));
            }
        }

        // Their own copy of the rota always has them, and says which of it
        // nobody else is shown.
        Assert.Equal(
            sharesGigs ? both : [.. both.Select(outing => $"{outing} только вам")],
            await OwnOutingsAsync(crew.Worker, crew.Team));
    }

    [Fact]
    public async Task A_planner_working_elsewhere_is_not_free_on_their_own_board()
    {
        var crew = await OutfitAsync("gigplanner");

        // The manager took a night elsewhere and keeps it from the crew.
        await ShareGigsAsync(crew.Manager, crew.Team, share: false);

        var night = await ListingAsync(crew.Venue, "freelance", Day(19), "18:00", "02:00");

        await ReplyAsync(crew.Manager, night, quiet: false);
        await PickAsync(crew.Venue, night);

        // Their own board knows they are busy that evening.
        var own = await WhoAsync(crew.Manager, crew.Team, Day(19));

        Assert.Contains("Марта", own.Out);
        Assert.DoesNotContain("Марта", own.Free);

        // The owner is not told: to them the manager is simply free.
        var owner = await WhoAsync(crew.Owner, crew.Team, Day(19));

        Assert.Contains("Марта", owner.Free);
        Assert.DoesNotContain("Марта", owner.Out);
    }

    [Fact]
    public async Task Gigs_shown_to_the_crew_go_again_when_the_switch_is_turned_off()
    {
        var crew = await TookGigsAsync("gigoff", keepsShifts: false, sharesGigs: true);

        Assert.Equal(2, (await OutingsAsync(crew.Mate, crew.Team, Worker)).Length);

        await ShareGigsAsync(crew.Worker, crew.Team, share: false);

        Assert.Empty(await OutingsAsync(crew.Mate, crew.Team, Worker));
    }

    [Fact]
    public async Task Nobody_is_shown_their_crews_gigs_kept_back_as_their_own()
    {
        var crew = await TookGigsAsync("gigmark", keepsShifts: false, sharesGigs: false);

        // The mark is the reader's own and nobody else's: a colleague's gig is
        // either shown, as anybody's would be, or not sent at all.
        foreach (var reader in new[] { crew.Owner, crew.Manager, crew.Mate })
        {
            var rota = await RotaAsync(reader, crew.Team);

            Assert.DoesNotContain(
                rota.GetProperty("gig_outings").EnumerateArray(),
                outing => outing.GetProperty("only_you").GetBoolean());
        }
    }

    /// <summary>Somebody who only asked about a seat — a maybe, not a yes — and a venue that pressed accept. By their own settings this person shows the crew everything, gigs included.</summary>
    private async Task<(Outfit Crew, int Seat)> AskedAsync(string name)
    {
        var crew = await OutfitAsync(name);
        var seat = await ListingAsync(crew.Venue, "permanent", Day(15), "12:00", "20:00");

        // Gigs shown to the crew, so that only the quiet reply is in question.
        await ShareGigsAsync(crew.Worker, crew.Team);

        await ReplyAsync(crew.Worker, seat, quiet: true);
        await PickAsync(crew.Venue, seat);

        return (crew, seat);
    }

    [Fact]
    public async Task A_venues_yes_to_somebody_who_only_asked_is_not_on_their_crews_rota()
    {
        var (crew, seat) = await AskedAsync("gigasked");

        foreach (var reader in new[] { crew.Owner, crew.Manager, crew.Mate })
            Assert.Empty((await RotaAsync(reader, crew.Team)).GetProperty("gig_outings").EnumerateArray());

        // Their own yes is what makes it time the crew cannot count on.
        await AgreeAsync(crew.Worker, seat);

        foreach (var reader in new[] { crew.Owner, crew.Manager, crew.Mate })
            Assert.Equal([$"{Day(15)} 12:00–20:00"], await OutingsAsync(reader, crew.Team, Worker));
    }

    [Fact]
    public async Task A_venues_yes_to_somebody_who_only_asked_leaves_them_free_to_whoever_plans()
    {
        var (crew, seat) = await AskedAsync("gigmaybe");

        foreach (var planner in new[] { crew.Owner, crew.Manager })
        {
            var who = await WhoAsync(planner, crew.Team, Day(15));

            Assert.DoesNotContain(Worker, who.Out);
            Assert.Contains(Worker, who.Free);
        }

        await AgreeAsync(crew.Worker, seat);

        foreach (var planner in new[] { crew.Owner, crew.Manager })
        {
            var who = await WhoAsync(planner, crew.Team, Day(15));

            Assert.Contains(Worker, who.Out);
            Assert.DoesNotContain(Worker, who.Free);
        }
    }

    // ==== A shift its owner keeps back, on the rota and in the night's pool ====

    /// <summary>A shift on the day that takes this share of the pool.</summary>
    private static async Task PooledAsync(HttpClient client, string date, decimal percent)
    {
        var shift = await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "18:00",
            end_time = "02:00",
            salary_period = "hour",
            salary_amount = 250m,
            break_minutes = 0,
            tip_source = "pool",
            tip_pool_percent = percent,
        }));

        await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{date}", new
        {
            shifts = new[]
            {
                new
                {
                    shift_id = shift.GetProperty("id").GetInt32(),
                    worked = false,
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

    /// <summary>The reader's own shift on a day, by the id the rota knows it by. Their own always comes back, kept or not.</summary>
    private static async Task<int> OwnPlacementAsync(HttpClient client, int team, string date)
        => (await RotaAsync(client, team)).GetProperty("entries").EnumerateArray()
            .Single(entry => entry.GetProperty("is_mine").GetBoolean()
                && entry.GetProperty("date").GetString() == date)
            .GetProperty("day_shift_id").GetInt32();

    /// <summary>Whose shifts the rota shows this reader on a day.</summary>
    private static async Task<string> OnTheRotaAsync(HttpClient reader, int team, string date)
    {
        var rota = await RotaAsync(reader, team);

        var names = rota.GetProperty("members").EnumerateArray().ToDictionary(
            member => member.GetProperty("member_id").GetInt32(),
            member => member.GetProperty("display_name").GetString()!);

        return string.Join(", ", rota.GetProperty("entries").EnumerateArray()
            .Where(entry => entry.GetProperty("date").GetString() == date)
            .Select(entry => names[entry.GetProperty("member_id").GetInt32()])
            .Order());
    }

    [Fact]
    public async Task A_shift_kept_from_the_crew_is_on_nobodys_rota_but_its_owners()
    {
        var crew = await OutfitAsync("rotakept");

        await PooledAsync(crew.Worker, Day(9), 30m);
        await PooledAsync(crew.Mate, Day(9), 30m);

        Assert.Equal("Уляна, Хома", await OnTheRotaAsync(crew.Mate, crew.Team, Day(9)));

        await KeepPrivateAsync(crew.Worker, crew.Team);

        foreach (var reader in new[] { crew.Owner, crew.Manager, crew.Mate })
            Assert.Equal("Хома", await OnTheRotaAsync(reader, crew.Team, Day(9)));

        // Hiding a shift is not losing it: its owner still sees it there.
        Assert.Equal("Уляна, Хома", await OnTheRotaAsync(crew.Worker, crew.Team, Day(9)));

        // One shown on purpose is shown, whatever the default says.
        var kept = await OwnPlacementAsync(crew.Worker, crew.Team, Day(9));

        (await crew.Worker.PutAsJsonAsync(
            $"/shifter/v1/teams/shifts/{kept}/visibility", new { visible = true })).EnsureSuccessStatusCode();

        Assert.Equal("Уляна, Хома", await OnTheRotaAsync(crew.Owner, crew.Team, Day(9)));

        // And one hidden on purpose is hidden, by somebody who shows the rest.
        var shown = await OwnPlacementAsync(crew.Mate, crew.Team, Day(9));

        (await crew.Mate.PutAsJsonAsync(
            $"/shifter/v1/teams/shifts/{shown}/visibility", new { visible = false })).EnsureSuccessStatusCode();

        foreach (var reader in new[] { crew.Owner, crew.Manager, crew.Worker })
            Assert.Equal("Уляна", await OnTheRotaAsync(reader, crew.Team, Day(9)));
    }

    /// <summary>Who the pool is divided between, as this reader is shown it, and what is left over.</summary>
    private static async Task<string> PoolAsync(HttpClient reader, int team, string date)
    {
        var pool = await Read(await reader.GetAsync($"/shifter/v1/teams/{team}/planner/pool?date={date}"));

        var names = pool.GetProperty("shares").EnumerateArray()
            .Select(share => share.GetProperty("name").GetString()!)
            .Order();

        var left = pool.GetProperty("unallocated").GetDecimal()
            .ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        return $"{string.Join(", ", names)} · {left}";
    }

    [Fact]
    public async Task A_shift_kept_from_the_crew_is_not_counted_out_in_front_of_it()
    {
        var crew = await OutfitAsync("poolkept");

        // Two people on the pool that night, thirty percent each.
        await PooledAsync(crew.Worker, Day(9), 30m);
        await PooledAsync(crew.Mate, Day(9), 30m);

        var kept = await OwnPlacementAsync(crew.Worker, crew.Team, Day(9));

        await Read(await crew.Owner.PostAsJsonAsync(
            $"/shifter/v1/teams/{crew.Team}/planner/pool", new { date = Day(9), amount = 1000m }));

        // Nothing kept back yet, and the night divides between both.
        Assert.Equal("Уляна, Хома · 400", await PoolAsync(crew.Mate, crew.Team, Day(9)));

        await KeepPrivateAsync(crew.Worker, crew.Team);

        // The rota no longer shows that shift to anybody else, and the pool is
        // the same shift read a second time: it does not say who stood where.
        foreach (var reader in new[] { crew.Owner, crew.Manager, crew.Mate })
            Assert.Equal("Хома · 700", await PoolAsync(reader, crew.Team, Day(9)));

        // Their own share is still theirs to see.
        Assert.Equal("Уляна, Хома · 400", await PoolAsync(crew.Worker, crew.Team, Day(9)));

        // Showing that one shift puts it back in front of everybody.
        (await crew.Worker.PutAsJsonAsync(
            $"/shifter/v1/teams/shifts/{kept}/visibility", new { visible = true })).EnsureSuccessStatusCode();

        Assert.Equal("Уляна, Хома · 400", await PoolAsync(crew.Owner, crew.Team, Day(9)));

        // And one shift hidden by somebody who otherwise shows everything
        // leaves the split the same way.
        await PooledAsync(crew.Manager, Day(9), 20m);

        var hidden = await OwnPlacementAsync(crew.Manager, crew.Team, Day(9));

        Assert.Equal("Марта, Уляна, Хома · 200", await PoolAsync(crew.Mate, crew.Team, Day(9)));

        (await crew.Manager.PutAsJsonAsync(
            $"/shifter/v1/teams/shifts/{hidden}/visibility", new { visible = false })).EnsureSuccessStatusCode();

        Assert.Equal("Уляна, Хома · 400", await PoolAsync(crew.Mate, crew.Team, Day(9)));
        Assert.Equal("Марта, Уляна, Хома · 200", await PoolAsync(crew.Manager, crew.Team, Day(9)));
    }
}
