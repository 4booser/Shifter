using System.Security.Claims;
using Shifter.Api.Extensions;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Account;
using Shifter.Application.Features.Import;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Api.Controllers;

/// <summary>The rota photographed on the wall becomes rows on the calendar.</summary>
// The uploads carry no [FromForm]: a file is bound from the form whatever it
// says, and Swashbuckle refuses to describe an IFormFile that says so, which
// took the whole OpenAPI document down with it.
[Authorize]
[Route("shifter/v1/import")]
public class ImportController : ControllerBase
{
    private const int MaxBytes = 8 * 1024 * 1024;

    private static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    private readonly PhotoImportService _service;
    private readonly CsvImportService _csv;
    private readonly ShifterDbContext _db;

    public ImportController(PhotoImportService service, CsvImportService csv, ShifterDbContext db)
    {
        _service = service;
        _csv = csv;
        _db = db;
    }

    /// <summary>Reads a file and writes nothing.</summary>
    /// <param name="date">The date column a person chose over the guess, where they did.</param>
    /// <param name="order">"dmy" or "mdy", where a person said which way round the dates are written.</param>
    [HttpPost("csv/preview")]
    [RequestSizeLimit(CsvMaxBytes + 1024)]
    /// <param name="mapping">The columns a person pointed at, as the import takes them, so the preview reads by those.</param>
    public async Task<ActionResult> CsvPreview(
        IFormFile file,
        [FromForm] int? date,
        [FromForm] string? mapping,
        [FromForm] string? order,
        CancellationToken ct)
    {
        var preview = await _csv.ReadAsync(
            CurrentUserId(),
            await ReadTableAsync(file, ct),
            date,
            mapping is null ? null : Columns(mapping),
            ParseOrder(order),
            ct);

        return Ok(new
        {
            header = preview.Header,
            mapping = preview.Mapping,
            total = preview.TotalRows,
            problems = preview.Problems,
            // The days of the file that are here already, which the import
            // will not touch: named before anything is written.
            taken = preview.Taken.Select(date => date.ToString("yyyy-MM-dd")),
            // Which way round 03/04 was read, and whether the file itself
            // settled it or the person should be asked.
            order = OrderName(preview.Order),
            ambiguous = preview.Ambiguous,
            rows = preview.Rows.Select(row => new
            {
                date = row.Date,
                // The date as it will be written, beside what the file said,
                // so a month moved by a misread order shows before it lands.
                day = row.Day?.ToString("yyyy-MM-dd"),
                hours = row.Hours,
                earned = row.Earned,
                tips = row.Tips,
                place = row.Place,
                currency = row.Currency,
                note = row.Note,
                taken = row.Taken,
                problem = row.Problem,
            }),
        });
    }

    /// <summary>Writes the file under the mapping a person confirmed.</summary>
    [HttpPost("csv")]
    [RequestSizeLimit(CsvMaxBytes + 1024)]
    public async Task<ActionResult> CsvApply(
        IFormFile file,
        [FromForm] string mapping,
        [FromForm] string? start,
        [FromForm] string? order,
        CancellationToken ct)
    {
        var columns = Columns(mapping ?? "{}");

        // Midday where the file has no times. The app does not invent an
        // evening shift out of a row that only says eight hours — the person
        // chooses the hour on the preview screen and owns that choice.
        var from = TimeOnly.TryParse(start, out var parsed) ? parsed : new TimeOnly(12, 0);

        var written = await _csv.ApplyAsync(
            CurrentUserId(), await ReadTableAsync(file, ct), columns, from, ParseOrder(order), ct);

        return Ok(new
        {
            days = written.Days,
            skipped = written.Skipped,
            places = written.Places,
        });
    }

    private static Dictionary<string, int> Columns(string mapping)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(mapping)
                ?? throw new ValidationException("The column mapping did not parse.");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new ValidationException("The column mapping did not parse.");
        }
    }

    /// <summary>Nothing said, or anything else, is the file's own reading.</summary>
    private static DateOrder? ParseOrder(string? order) => order switch
    {
        "dmy" => DateOrder.DayFirst,
        "mdy" => DateOrder.MonthFirst,
        _ => null,
    };

    private static string OrderName(DateOrder order) => order == DateOrder.MonthFirst ? "mdy" : "dmy";

    /// <summary>A photographed receipt, read into the beginnings of an expense.</summary>
    // A model call costs money, and a photograph is the most expensive one in
    // the app — the same reason the assistant and the daily brief carry a
    // ceiling. The spreadsheet above is read by our own code and carries none.
    [HttpPost("receipt")]
    [EnableRateLimiting(HardeningExtensions.AssistantPolicy)]
    [RequestSizeLimit(MaxBytes + 1024)]
    public async Task<ActionResult> Receipt(
        IFormFile photo, [FromQuery] DateOnly? today, [FromServices] Shifter.Application.Common.Time.UserToday userToday, CancellationToken ct)
    {
        if (!_service.Enabled) return NotFound();

        // No photograph at all is what one too large for the route arrives
        // as: the form it came in was never read. Said before the consent is
        // asked for, so nobody agrees only to be told the photo cannot go.
        if (photo is null || photo.Length is 0 or > MaxBytes)
            throw new ValidationException("The photo must be under 8 MB.");

        await RequirePhotoConsentAsync(ct);

        if (!MediaTypes.ContainsKey(Path.GetExtension(photo.FileName)))
            throw new ValidationException("JPEG, PNG, WebP or GIF — HEIC needs converting first.");

        using var stream = new MemoryStream();

        await photo.CopyToAsync(stream, ct);

        var read = await _service.ReadReceiptAsync(
            CurrentUserId(),
            stream.ToArray(),
            // The client's own date: a receipt read at 01:00 in Kyiv is not
            // from yesterday, whatever the server's clock says.
            today ?? await userToday.OfAsync(CurrentUserId(), ct),
            ct);

        return Ok(new
        {
            amount = read.Amount,
            date = read.Date?.ToString("yyyy-MM-dd"),
            merchant = read.Merchant,
            currency = read.Currency,
        });
    }

    private const int CsvMaxBytes = 4 * 1024 * 1024;

    /// <summary>The upload as rows of cells: a CSV in any encoding Excel writes, or an Excel workbook.</summary>
    private static async Task<List<string[]>> ReadTableAsync(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length is 0 or > CsvMaxBytes)
            throw new ValidationException("The file must be under 4 MB.");

        using var buffer = new MemoryStream((int)file.Length);

        await file.CopyToAsync(buffer, ct);

        return CsvImportService.Grid(buffer.ToArray());
    }

    [HttpPost("schedule")]
    [EnableRateLimiting(HardeningExtensions.AssistantPolicy)]
    [RequestSizeLimit(MaxBytes + 1024)]
    public async Task<ActionResult> Schedule(
        IFormFile photo,
        [FromForm] string employee,
        [FromForm] int year,
        [FromForm] int month,
        CancellationToken ct)
    {
        if (!_service.Enabled) return NotFound();

        // No photograph at all is what one too large for the route arrives
        // as: the form it came in was never read. Said before the consent is
        // asked for, so nobody agrees only to be told the photo cannot go.
        if (photo is null || photo.Length is 0 or > MaxBytes)
            throw new ValidationException("The photo must be under 8 MB.");

        await RequirePhotoConsentAsync(ct);

        var extension = Path.GetExtension(photo.FileName);

        if (!MediaTypes.ContainsKey(extension))
            throw new ValidationException("JPEG, PNG, WebP or GIF — HEIC needs converting first.");

        if (employee.Trim().Length is < 1 or > 80)
            throw new ValidationException("Say how you are written in the rota.");

        if (month is < 1 or > 12 || year is < 2000 or > 2100)
            throw new ValidationException("The month looks wrong.");

        using var stream = new MemoryStream();

        await photo.CopyToAsync(stream, ct);

        var days = await _service.ReadAsync(
            CurrentUserId(), stream.ToArray(), employee.Trim(), year, month, ct);

        return Ok(new { days });
    }

    /// <summary>
    /// A photo is read by an outside service, so it is read only for an account
    /// that has agreed to that. Refused here, before the service is called,
    /// with a code the client answers by asking, in the very action that
    /// needed the answer.
    /// </summary>
    private async Task RequirePhotoConsentAsync(CancellationToken ct)
    {
        if (await OutsideConsent.PhotoReadingAsync(_db, CurrentUserId(), ct)) return;

        throw new ConflictException(
            "Reading a photo sends it to an outside service, and this account has not agreed to that yet. It is switched on in the account settings, under Outside services.",
            OutsideConsent.PhotoCode);
    }

    private int CurrentUserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(id, out var userId))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return userId;
    }
}
