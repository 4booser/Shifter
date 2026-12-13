using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Business.Services;

/// <summary>«Если возьму эти смены» — a week priced before anybody commits to it.</summary>
public sealed class DraftPricer
{
    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;

    public DraftPricer(ShifterDbContext db, AppClock? clock = null)
    {
        _db = db;
        _clock = clock ?? new AppClock();
    }

    public sealed record Priced(
        decimal Base,
        double Hours,
        /// <summary>The premium the draft adds, given the real week around it.</summary>
        decimal OvertimeExtra,
        double OvertimeHours,
        decimal Total);

    public async Task<Priced> PriceAsync(
        int userId, int shiftId, DateOnly[] dates, CancellationToken ct)
    {
        if (dates.Length is 0 or > 31)
            throw new ValidationException("A draft is between one day and a month.", ErrorCodes.RangeTooLong);

        var template = await _db.Shifts
            .AsNoTracking()
            .Include(shift => shift.Location)
            .FirstOrDefaultAsync(shift => shift.Id == shiftId && shift.UserId == userId, ct)
            ?? throw new NotFoundException("No such shift.", ErrorCodes.ShiftMissing);

        // The weeks the draft touches, whole: the fifth shift's price depends
        // on the four real ones already sitting in that week.
        var from = dates.Min().AddDays(-7);
        var to = dates.Max().AddDays(7);

        var real = await _db.Days
            .AsNoTracking()
            .Include(day => day.Shifts)!
            .ThenInclude(entry => entry.Shift)
            .Where(day => day.UserId == userId && day.Date >= from && day.Date <= to)
            .ToArrayAsync(ct);

        // Real hours where the person is, as the calendar will count them.
        var zone = await UserZones.OfAsync(_db, _clock, userId, ct);

        foreach (var day in real) day.InZone(zone);

        var locations = real
            .SelectMany(day => day.Shifts ?? [])
            .Select(entry => entry.Shift?.Location)
            .Where(location => location is not null)
            .Cast<Location>()
            .Concat(template.Location is null ? [] : [template.Location])
            .DistinctBy(location => location.Id)
            .ToDictionary(location => location.Id);

        // The ghosts: the template placed on each date, marked worked so the
        // overtime walk counts them. They exist in memory and nowhere else.
        // Only on dates with no day yet: a day already there takes its ghost
        // below, and a ghost day beside it priced the same shift twice.
        var ghosts = dates
            .Where(date => !real.Any(day => day.Date == date))
            .Select(date => new Day
            {
                UserId = userId,
                Date = date,
                Shifts = [Ghost(template, date)],
            }.InZone(zone))
            .ToArray();

        // The real week is priced twice: once as it stands, once with the
        // ghosts in it. The draft's worth is the difference — which is the
        // only way the fifth shift can come out dearer than the fourth.
        var before = OvertimeRule.ByPlace(real, locations)
            .Values.Sum(pair => pair.Extra);
        var beforeHoursTotal = OvertimeRule.ByPlace(real, locations)
            .Values.Sum(pair => pair.Hours);

        // On days that already exist the ghost joins the day rather than
        // replacing it — a draft evening on top of a real lunch is exactly
        // the double somebody is pricing. Mutating the tracked-nowhere copies
        // is safe: AsNoTracking means these rows die with the request.
        foreach (var day in real)
        {
            if (!dates.Contains(day.Date)) continue;
            if ((day.Shifts ?? []).Any(entry => entry.ShiftId == shiftId)) continue;

            day.Shifts = [.. day.Shifts ?? [], Ghost(template, day.Date).On(day.Date, zone)];
        }

        var withGhosts = real.Concat(ghosts).ToArray();
        var after = OvertimeRule.ByPlace(withGhosts, locations)
            .Values.Sum(pair => pair.Extra);
        var afterHours = OvertimeRule.ByPlace(withGhosts, locations)
            .Values.Sum(pair => pair.Hours);

        var ghostPlacements = withGhosts
            .Where(day => dates.Contains(day.Date))
            .SelectMany(day => (day.Shifts ?? []).Where(entry => entry.ShiftId == shiftId))
            .ToArray();

        // Per-shift pay, which is zero for a weekly or monthly template —
        // and that zero is the honest answer, not an omission: extra days on
        // a fixed wage add nothing to it. What they can add is overtime, and
        // that is counted above.
        var basePay = ghostPlacements.Sum(entry => entry.Pay);
        var hours = ghostPlacements.Sum(entry => entry.PaidDuration.TotalHours);
        var overtimeExtra = Math.Max(0m, after - before);

        return new Priced(
            Kopecks.Round(basePay),
            Math.Round(hours, 2),
            Kopecks.Round(overtimeExtra),
            Math.Round(Math.Max(0, afterHours - beforeHoursTotal), 2),
            Kopecks.Round(basePay + overtimeExtra));
    }

    private static DayShift Ghost(Shift template, DateOnly date)
    {
        var ghost = DayShift.From(template, worked: true, date);

        ghost.Shift = template;

        return ghost;
    }
}
