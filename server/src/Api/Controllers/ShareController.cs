using System.Net;
using System.Text;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using Shifter.Api.Extensions;
using Shifter.Api.Pages;
using Shifter.Application.Features.Gigs;
using Shifter.Application.Features.Telegram;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Text;

namespace Shifter.Api.Controllers;

/// <summary>The pages a stranger opens: a shared shift at shifter.ink/g/{slug} and somebody's record at /c/{slug}.</summary>
[AllowAnonymous]
[ScriptlessPages]
[Route("g")]
public class ShareController : ControllerBase
{
    private readonly ShifterDbContext _db;
    private readonly ModerationOptions _moderation;

    public ShareController(ShifterDbContext db, Microsoft.Extensions.Options.IOptions<ModerationOptions> moderation)
    {
        _db = db;
        _moderation = moderation.Value;
    }

    /// <summary>The listing behind a public link, when it may have a public page at all.</summary>
    private Task<GigListing?> PublicAsync(string slug, CancellationToken ct)
    {
        // Nobody reviews a listing before it goes up, so a page anybody can
        // open, with the text and the photos served from this domain, waits
        // until the account behind it has been around for a while. Taken
        // down, or posted by an account the board is closed to, it is not
        // there either. Inside the app the board shows it from the start.
        DateTime established = DateTime.UtcNow.AddDays(-Math.Max(0, _moderation.NewAccountDays));

        return _db.GigListings
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.ShareSlug == slug
                && row.Status != GigStatus.Closed
                && row.HiddenAt == null
                && row.Owner!.GigBannedAt == null
                // A demonstration's listing is on nobody else's board, so it
                // has no page for strangers either, whatever the wait above.
                && row.Owner.DemoUntil == null
                && row.Owner.CreatedAt <= established, ct);
    }

    /// <summary>A numeric link is no longer a preview.</summary>
    [HttpGet("{id:int}")]
    public IActionResult Numeric(int id) => Redirect("/gigs");

    [HttpGet("{slug:length(12)}")]
    public async Task<IActionResult> Preview(string slug, CancellationToken ct)
    {
        var gig = await PublicAsync(slug, ct);

        if (gig is null) return Redirect("/gigs");

        bool uk = PublicPage.WantsUkrainian(Request);
        var culture = uk ? Figures.Uk : Figures.Ru;

        var trade = (uk ? GigRules.CategoryUk : GigRules.CategoryRu)
            .GetValueOrDefault(gig.Category, GigRules.CategoryNames[gig.Category]);
        var pay = new List<string>();

        if (gig.PayAmount > 0)
        {
            var period = gig.PayPeriod switch
            {
                "hour" => uk ? "за годину" : "за час",
                "month" => uk ? "на місяць" : "в месяц",
                _ => uk ? "за зміну" : "за смену",
            };

            // A page anybody can open, with a wage on it, grouped by
            // whatever culture the server happened to start with.
            pay.Add($"{Figures.Money(gig.PayAmount, culture)} {period}");
        }

        if (gig.PayPercent is decimal percent)
            pay.Add($"{percent.ToString(culture)}% {(uk ? "з продажів" : "с продаж")}");

        var title = $"{gig.Title} — {gig.Venue}";
        var description =
            $"{gig.City} · {gig.Date:dd.MM} · {gig.StartTime:HH\\:mm}–{gig.EndTime:HH\\:mm}"
            + (pay.Count > 0 ? $" · {string.Join(" + ", pay)}" : "")
            + $" · {(gig.Employment == GigEmployment.Permanent
                ? uk ? "постійна робота" : "постоянная работа"
                : uk ? "разова зміна" : "разовая смена")}"
            + $" · {trade}";

        // The card's first photo is the preview image, served from the sibling
        // endpoint because an og:image must be a URL, never a data URI.
        var origin = $"{Request.Scheme}://{Request.Host}";
        var image = await _db.GigPhotos.AnyAsync(photo => photo.ListingId == gig.Id, ct)
            ? $"{origin}/g/{gig.ShareSlug}/photo"
            : $"{origin}/icon-512.png";

        var head = $"""
            <meta name="description" content="{Escape(description)}">
            <meta property="og:type" content="website">
            <meta property="og:site_name" content="Shifter">
            <meta property="og:title" content="{Escape(title)}">
            <meta property="og:description" content="{Escape(description)}">
            <meta property="og:image" content="{Escape(image)}">
            <meta property="og:url" content="{Escape($"{origin}/g/{gig.ShareSlug}")}">
            <meta name="twitter:card" content="summary_large_image">
            """;

        // This page used to carry a zero-second meta refresh to /gigs, so
        // everything below was written and then thrown away: somebody followed
        // a link to one shift and landed on a board of all of them, with no way
        // back to the one they were sent. The page shows what was shared and
        // offers the board as a next step, which is what the link promised.
        // Crawlers were always reading the meta tags above and are unaffected.
        var body = $"""
            <h1>{Escape(title)}</h1>
            <p class="lede">{Escape(description)}</p>
            <p><a href="/gigs">{(uk ? "Відкрити на біржі Shifter" : "Открыть на бирже Shifter")} →</a></p>
            <p class="roles"><a href="/gigs?report={Escape(gig.ShareSlug)}" rel="nofollow">{(uk ? "Поскаржитися на вакансію" : "Пожаловаться на вакансию")}</a></p>
            """;

        return Content(
            PublicPage.Render(uk, $"{Escape(title)} · Shifter", head, body),
            "text/html; charset=utf-8",
            Encoding.UTF8);
    }

    /// <summary>The listing's first photo, for crawlers building a preview.</summary>
    /// <remarks>The address stays the same while the photo behind it may change with an edit, so it is kept for an hour
    /// rather than for good, and the photo's own key is its tag: asked again with it, the answer is "nothing changed"
    /// until the cover is a different picture.</remarks>
    [HttpGet("{slug:length(12)}/photo")]
    public async Task<IActionResult> Photo(string slug, CancellationToken ct)
    {
        var gig = await PublicAsync(slug, ct);

        if (gig is null) return NotFound();

        var cover = await _db.GigPhotos
            .AsNoTracking()
            .Where(photo => photo.ListingId == gig.Id)
            .OrderBy(photo => photo.Position).ThenBy(photo => photo.Id)
            .Select(photo => new { photo.Key, photo.Data })
            .FirstOrDefaultAsync(ct);

        if (cover is null) return NotFound();

        Response.Headers.CacheControl = "public, max-age=3600";

        return File(
            cover.Data,
            "image/jpeg",
            lastModified: null,
            entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{cover.Key}\""));
    }

    private static string Escape(string value) => WebUtility.HtmlEncode(value);

    /// <summary>Somebody's work history, at a link they chose to hand out.</summary>
    [HttpGet("~/c/{slug:length(12)}")]
    public async Task<IActionResult> Card(
        [FromServices] Shifter.Infrastructure.Repositories.Interfaces.IShifterQuery query,
        [FromServices] Shifter.Application.Common.Time.UserToday userToday,
        string slug,
        CancellationToken ct)
    {
        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.CardSlug == slug, ct);

        if (user is null) return Redirect("/");

        // The owner's date, not the app's and not the stranger's: it is their
        // record, and it runs to the day their own screen says, so a shift
        // they worked this evening is on the page they hand out tonight.
        DateOnly today = await userToday.OfAsync(user.Id, ct);

        bool uk = PublicPage.WantsUkrainian(Request);

        var culture = uk ? Figures.Uk : Figures.Ru;

        var days = await query.GetDaysInRangeAsync(user.Id, new DateOnly(2000, 1, 1), today, ct);
        var places = await query.GetLocationsAsync(user.Id, true, ct);

        var history = Shifter.Application.Features.business.Services.WorkHistory.Of(
            days, places.ToDictionary(place => place.Id), today, user.CardShowsMoney);

        // «2025-08 — 2026-09» on the one page a stranger reads about somebody's
        // work. The app's own record page has said «август 2025 — сентябрь
        // 2026» for months; this, which is the copy handed to an employer,
        // had not.
        string Month(string yyyyMM) =>
            DateOnly.TryParseExact($"{yyyyMM}-01", "yyyy-MM-dd", out var date)
                // «MMMM», not «LLLL»: the standalone-month specifier is an
                // ICU one and .NET emits it literally, so the page read «LLLL
                // 2025». Without a day in the pattern .NET already gives the
                // nominative, which is what a month standing alone wants.
                ? date.ToString("MMMM yyyy", culture)
                : yyyyMM;

        string name = $"{user.FirstName} {user.LastName}".Trim();
        string shiftsWord = uk
            ? TelegramCommands.Plural(history.shifts, "зміна", "зміни", "змін")
            // Declined: this page is the one a stranger reads, and it said
            // «1 смен» to anyone with a first month behind them.
            : TelegramCommands.Plural(history.shifts, "смена", "смены", "смен");
        string headline = history.shifts == 0
            ? uk ? "Поки без записів" : "Пока без записей"
            : $"{history.months} {(uk ? "міс" : "мес")} · {history.shifts} {shiftsWord} · {Figures.Count(history.hours, culture)} {(uk ? "год" : "ч")}";

        string Shifts(int count) => uk
            ? $"{count} {TelegramCommands.Plural(count, "зміна", "зміни", "змін")}"
            : $"{count} {TelegramCommands.Plural(count, "смена", "смены", "смен")}";

        var rows = history.places
            .Select(place => user.CardShowsPlaces
                ? $"{Escape(place.name)} · {Month(place.from)} — {Month(place.to)} · {Shifts(place.shifts)}"
                : $"{Month(place.from)} — {Month(place.to)} · {Shifts(place.shifts)}")
            .ToArray();

        string items = string.Join("", rows.Select(row => $"<li>{row}</li>"));
        string roles = string.Join(", ", history.roles.Select(Escape));

        string body = $"""
            <h1>{Escape(name)}</h1>
            <p class="big">{headline}</p>
            <ul>{items}</ul>
            {(roles.Length > 0
                // Bare, this line read «Вечер, День» to somebody who had no way
                // to know it was a list of jobs. The app's own record page
                // labels it; the copy handed to an employer did not.
                ? $"<p class=\"roles\"><b>{(uk ? "На чому стояли" : "На чём стояли")}:</b> {roles}</p>"
                : "")}
            """;

        return Content(
            // Not a page for search results: it is somebody's work record,
            // reachable only by the link they chose to hand out.
            PublicPage.Render(
                uk,
                $"{Escape(name)} — Shifter",
                "<meta name=\"robots\" content=\"noindex\">",
                body,
                uk ? "Пораховано за записаними змінами в" : "Посчитано по записанным сменам в"),
            "text/html; charset=utf-8");
    }
}
