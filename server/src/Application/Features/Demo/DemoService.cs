using System.Security.Cryptography;

using Microsoft.Extensions.Logging;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Demo;

/// <summary>«Посмотреть на примере»: an account made up on the spot, with half a year behind it, and a way in.</summary>
public sealed class DemoService
{
    private readonly ShifterDbContext _db;
    private readonly IAuthTokenIssuer _issuer;
    private readonly AppClock _clock;
    private readonly ILogger<DemoService> _logger;

    public DemoService(ShifterDbContext db, IAuthTokenIssuer issuer, AppClock clock, ILogger<DemoService> logger)
    {
        _db = db;
        _issuer = issuer;
        _clock = clock;
        _logger = logger;
    }

    public async Task<AuthResponseDto> StartAsync(CancellationToken ct)
    {
        // Yesterday's visitors are not swept here any more: DemoSweeper does
        // it every hour, through the account delete.

        DateTime now = DateTime.UtcNow;

        var user = new User
        {
            FirstName = "Аня",
            LastName = "Пример",
            // Deliberately impossible to log into: a demonstration account is
            // reached by pressing the button, and a password would make it an
            // account somebody could come back to and find swept.
            Login = $"demo-{Slug()}",
            PasswordHash = null,
            CreatedAt = now,
            LastLogin = now,
            DemoUntil = now + DemoWorld.Lifetime,
            MonthlyGoal = 32_000m,
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);

        await DemoWorld.SeedAsync(_db, user, _clock.Today, ct);

        _logger.LogInformation("Demo account {UserId} seeded.", user.Id);

        return await _issuer.IssueAsync(user.Id, user.Login, ct);
    }

    private static string Slug()
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
}
