using Shifter.Application.Features.Clients;

using Xunit;

namespace Shifter.Tests;

/// <summary>What the request log may say about the build that asked, and which versions a policy can name.</summary>
public class ClientVersionTests
{
    [Theory]
    [InlineData("mobile/1.2.0+14 (ios)", "mobile/1.2.0+14 (ios)")]
    [InlineData("  mobile/1.0.0+1 (android)  ", "mobile/1.0.0+1 (android)")]
    [InlineData("web/4f2c1a9", "web/4f2c1a9")]
    public void ABuildThatNamesItselfIsWrittenDownAsItSaid(string header, string tag)
    {
        Assert.Equal(tag, ClientVersion.Tag(header));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("«»")]
    public void ARequestThatNamedNothingIsNone(string? header)
    {
        Assert.Equal("none", ClientVersion.Tag(header));
    }

    [Fact]
    public void NothingButTheVersionRidesIn()
    {
        // A line break would start a forged line of its own in the log.
        Assert.Equal("mobile/1.0.0+1 (ios)fake", ClientVersion.Tag("mobile/1.0.0+1 (ios)\r\nfake"));
        Assert.Equal(60, ClientVersion.Tag(new string('a', 500)).Length);
    }

    [Theory]
    [InlineData("1", "1")]
    [InlineData("1.4", "1.4")]
    [InlineData(" 1.4.2 ", "1.4.2")]
    [InlineData("10.0.12", "10.0.12")]
    public void AStoreVersionIsKept(string given, string kept)
    {
        Assert.Equal(kept, ClientVersion.Normalize(given));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1.2.0")]
    [InlineData("1.2.0-beta")]
    [InlineData("1.2.0.4")]
    [InlineData("1..2")]
    [InlineData("latest")]
    public void AnythingElseIsNoVersionAtAll(string? given)
    {
        Assert.Null(ClientVersion.Normalize(given));
    }
}
