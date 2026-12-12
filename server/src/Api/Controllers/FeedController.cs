using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using System.Linq;

namespace Shifter.Api.Controllers;

/// <summary>The calendar-subscription feed: a secret URL Google or Apple Calendar polls on its own schedule, so shifts…</summary>
[Route("")]
public class FeedController : ControllerBase
{
    /// <summary>Two months back for context, six ahead for planning.</summary>
    private static readonly (int Back, int Ahead) Range = (62, 186);

    private readonly ShifterDbContext _db;
    private readonly IDayHandler _days;
    private readonly IEventHandler _events;
    private readonly AppClock _clock;

    public FeedController(ShifterDbContext db, IDayHandler days, IEventHandler events, AppClock clock)
    {
        _db = db;
        _days = days;
        _events = events;
        _clock = clock;
    }

    [HttpGet("feed/{token}.ics")]
    [AllowAnonymous]
    [EnableRateLimiting(HardeningExtensions.FeedPolicy)]
    public async Task<IActionResult> Calendar(string token, CancellationToken ct)
    {
        if (token.Length is < 24 or > 64) return NotFound();

        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.FeedToken == token && u.IsActive, ct);

        if (user is null) return NotFound();

        // The window is counted from the person's own today, the zone that
        // places every event in the feed being read first anyway.
        var zone = await UserZones.OfAsync(_db, _clock, user.Id, ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(_clock.UtcNow, zone));
        var from = today.AddDays(-Range.Back);
        var to = today.AddDays(Range.Ahead);

        var days = await _days.ListAsync(user.Id, from, to, ct);
        var events = await _events.ListAsync(user.Id, from, to, ct);

        return File(
            Encoding.UTF8.GetBytes(Build(days.days, events, zone, _clock.UtcNow)),
            "text/calendar; charset=utf-8");
    }

    /// <summary>The feed's text.</summary>
    /// <param name="zone">Where the person's shifts happen, which is what their wall hours are read in.</param>
    /// <param name="now">When the feed is written: every event carries it as its DTSTAMP.</param>
    /// <remarks>
    /// A shift is written as hours on a wall clock, and a calendar app shown hours with no zone puts them in the zone
    /// of whatever device opens it: a phone abroad, or a calendar set to another zone, moved every shift by the
    /// difference. So the hours go out as the instants they are, in UTC, read in the person's own zone through the same
    /// rule that pays the night the clocks change; the calendar app turns them back into its own wall clock. The
    /// calendar also names the zone, which Google and Apple use for the calendar as a whole.
    /// </remarks>
    public static string Build(DayDto[] days, EventDto[] events, TimeZoneInfo zone, DateTime now)
    {
        // RFC 5545 asks for DTSTAMP in every event; strict readers drop an
        // event without one, or the whole feed. One instant for the response.
        var stamp = $"DTSTAMP:{now.ToUniversalTime():yyyyMMdd'T'HHmmss'Z'}";

        var lines = new List<string>
        {
            "BEGIN:VCALENDAR",
            "VERSION:2.0",
            "PRODID:-//Shifter//Feed//EN",
            "CALSCALE:GREGORIAN",
            "X-WR-CALNAME:Shifter",
            $"X-WR-TIMEZONE:{ZoneName(zone)}",
            // Subscribers poll; an hour is fresh enough for a rota.
            "X-PUBLISHED-TTL:PT1H",
        };

        foreach (var day in days)
        {
            foreach (var shift in day.shifts)
            {
                var start = day.date.ToDateTime(TimeOnly.Parse(shift.start_time));
                var end = day.date.ToDateTime(TimeOnly.Parse(shift.end_time));

                // The clock wrapping past midnight means the end is tomorrow.
                if (end <= start) end = end.AddDays(1);

                lines.Add("BEGIN:VEVENT");
                lines.Add($"UID:shift-{day.date:yyyyMMdd}-{shift.shift_id}@shifter.ink");
                lines.Add(stamp);
                lines.Add($"DTSTART:{ShiftClock.Instant(start, zone):yyyyMMdd'T'HHmmss'Z'}");
                lines.Add($"DTEND:{ShiftClock.Instant(end, zone):yyyyMMdd'T'HHmmss'Z'}");
                lines.Add($"SUMMARY:{Escape(shift.name)}");
                lines.Add($"STATUS:{(shift.worked ? "CONFIRMED" : "TENTATIVE")}");
                lines.Add("END:VEVENT");
            }
        }

        foreach (var entry in events)
        {
            lines.Add("BEGIN:VEVENT");
            lines.Add($"UID:event-{entry.id}-{entry.start_date:yyyyMMdd}@shifter.ink");
            lines.Add(stamp);
            lines.Add($"DTSTART;VALUE=DATE:{entry.start_date:yyyyMMdd}");
            lines.Add($"DTEND;VALUE=DATE:{entry.end_date.AddDays(1):yyyyMMdd}");
            lines.Add($"SUMMARY:{Escape(entry.name)}");
            lines.Add("END:VEVENT");
        }

        lines.Add("END:VCALENDAR");

        return string.Join("\r\n", lines.Select(Fold)) + "\r\n";
    }

    /// <summary>The zone as calendars name it: Europe/Kyiv, not a Windows name.</summary>
    private static string ZoneName(TimeZoneInfo zone)
        => zone.HasIanaId
            ? zone.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : "UTC";

    /// <summary>RFC 5545 folds at 75 octets, not 75 characters.</summary>
    private static string Fold(string line)
    {
        static int Octets(string text) => Encoding.UTF8.GetByteCount(text);

        if (Octets(line) <= 75) return line;

        var parts = new List<string>();
        var current = new StringBuilder();
        var limit = 75;

        foreach (var rune in line.EnumerateRunes())
        {
            var piece = rune.ToString();

            if (Octets(current.ToString()) + Octets(piece) > limit)
            {
                parts.Add(parts.Count == 0 ? current.ToString() : $" {current}");
                current.Clear();
                // A continuation line carries a leading space, and that space
                // is an octet like any other.
                limit = 74;
            }

            current.Append(piece);
        }

        if (current.Length > 0) parts.Add(parts.Count == 0 ? current.ToString() : $" {current}");

        return string.Join("\r\n", parts);
    }

    private static string Escape(string text)
        => text.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\n", "\\n");

    // ==== The owner's side ====

    [Authorize]
    [HttpGet("shifter/v1/feed")]
    public async Task<ActionResult> Current(CancellationToken ct)
    {
        var token = await _db.Users
            .Where(u => u.Id == CurrentUserId())
            .Select(u => u.FeedToken)
            .FirstOrDefaultAsync(ct);

        return Ok(new { token });
    }

    /// <summary>Creates or rotates: the previous link dies either way.</summary>
    [Authorize]
    [HttpPost("shifter/v1/feed")]
    public async Task<ActionResult> Rotate(CancellationToken ct)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        await _db.Users
            .Where(u => u.Id == CurrentUserId())
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.FeedToken, token), ct);

        return Ok(new { token });
    }

    [Authorize]
    [HttpDelete("shifter/v1/feed")]
    public async Task<ActionResult> Disable(CancellationToken ct)
    {
        await _db.Users
            .Where(u => u.Id == CurrentUserId())
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.FeedToken, (string?)null), ct);

        return NoContent();
    }

    private int CurrentUserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(id, out var userId))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return userId;
    }
}
