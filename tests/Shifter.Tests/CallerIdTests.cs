using System.Security.Claims;

using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;

using Xunit;

namespace Shifter.Tests;

/// <summary>
/// The caller's id as every controller, the limiter and the session check read it. A token that carries no number
/// is refused as unauthorised, the same on every route, rather than answered with a 500 on some of them.
/// </summary>
public class CallerIdTests
{
    private static ClaimsPrincipal Caller(params Claim[] claims) => new(new ClaimsIdentity(claims, "Bearer"));

    [Fact]
    public void The_id_on_the_token_is_the_caller()
    {
        var caller = Caller(new Claim(ClaimTypes.NameIdentifier, "42"));

        Assert.Equal(42, caller.FindUserId());
        Assert.Equal(42, caller.UserId());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("99999999999")]
    public void A_token_without_a_number_for_the_caller_is_refused(string? id)
    {
        var caller = id is null ? Caller() : Caller(new Claim(ClaimTypes.NameIdentifier, id));

        Assert.Null(caller.FindUserId());

        var refusal = Assert.Throws<UnauthorizedException>(() => caller.UserId());

        Assert.Equal(ErrorCodes.AuthClaims, refusal.Code);
    }

    [Fact]
    public void Nobody_signed_in_is_nobody()
        => Assert.Null(new ClaimsPrincipal(new ClaimsIdentity()).FindUserId());
}
