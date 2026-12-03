using System.Net;
using System.Net.Sockets;

using Shifter.Application.Features.Push;

using Xunit;

namespace Shifter.Tests;

/// <summary>The connection a browser notification leaves over. It goes to an address on the open internet, to the one the name was found at, and stays where it was sent.</summary>
public class PushTransportTests
{
    private const string Service = "fcm.googleapis.com";

    private static Func<string, CancellationToken, Task<IPAddress[]>> Answering(params string[] addresses)
        => (_, _) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray());

    /// <summary>Somebody listening on this machine, who counts who came.</summary>
    private static TcpListener Listening()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);

        listener.Start();

        return listener;
    }

    private static int Port(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    [Fact]
    public void An_answer_that_points_elsewhere_is_not_followed()
    {
        using var handler = PushTransport.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public void Nothing_stands_between_the_sender_and_the_address_it_looked_up()
    {
        using var handler = PushTransport.CreateHandler();

        Assert.False(handler.UseProxy);
        Assert.NotNull(handler.ConnectCallback);
    }

    [Fact]
    public void An_address_that_does_not_pick_up_is_given_up_on_within_the_time_a_send_has()
    {
        using var handler = PushTransport.CreateHandler();

        Assert.Equal(PushTransport.ConnectTimeout, handler.ConnectTimeout);
        Assert.True(PushTransport.ConnectTimeout < PushTransport.SendTimeout);
    }

    [Fact]
    public void One_send_takes_ten_seconds_at_the_most()
    {
        using HttpClient client = PushTransport.CreateClient();

        // The scheduler sends to everybody in turn, so this is how long one
        // address that never answers keeps the rest waiting.
        Assert.Equal(PushTransport.SendTimeout, client.Timeout);
        Assert.InRange(PushTransport.SendTimeout, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Left_to_connect_for_itself_the_client_goes_nowhere_but_the_open_internet()
    {
        // The client as the sender gets it, with nothing standing in for the
        // lookup: an address written as a number is its own answer, so this
        // asks nobody outside the machine.
        using HttpClient client = PushTransport.CreateClient();

        var failure = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync("https://127.0.0.1/", TestContext.Current.CancellationToken));

        var refusal = Assert.IsType<IOException>(failure.InnerException);

        Assert.Equal("127.0.0.1 does not resolve to a public address.", refusal.Message);
    }

    [Theory]
    // One address, and it is not on the open internet.
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.7")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    // Several, and one of them is not: all of them or none.
    [InlineData("142.250.74.106", "127.0.0.1")]
    [InlineData("127.0.0.1", "142.250.74.106")]
    public async Task A_name_that_resolves_anywhere_else_is_not_connected_to(params string[] addresses)
    {
        using var listener = Listening();
        using var handler = PushTransport.CreateHandler(Answering(addresses));
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

        // The port of the listener, so that a connection made in spite of the
        // rule would have somewhere to arrive and be seen.
        var failure = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.PostAsync($"http://{Service}:{Port(listener)}/fcm/send/dQw4w9WgXcQ", content: null, TestContext.Current.CancellationToken));

        var refusal = Assert.IsType<IOException>(failure.InnerException);

        Assert.Equal($"{Service} does not resolve to a public address.", refusal.Message);
        Assert.False(listener.Pending(), "Nobody was to be connected to.");
    }

    [Fact]
    public async Task A_name_that_resolves_to_nothing_is_not_connected_to()
    {
        using var handler = PushTransport.CreateHandler(Answering());
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

        var failure = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.PostAsync($"https://{Service}/fcm/send/dQw4w9WgXcQ", content: null, TestContext.Current.CancellationToken));

        Assert.IsType<IOException>(failure.InnerException);
    }

    [Fact]
    public async Task The_name_is_looked_up_once_and_as_it_was_written()
    {
        var asked = new List<string>();

        using var handler = PushTransport.CreateHandler((host, _) =>
        {
            asked.Add(host);

            return Task.FromResult(new[] { IPAddress.Loopback });
        });
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.PostAsync($"https://{Service}/fcm/send/dQw4w9WgXcQ", content: null, TestContext.Current.CancellationToken));

        Assert.Equal([Service], asked);
    }

    [Fact]
    public async Task The_connection_goes_to_the_address_it_was_given()
    {
        using var listener = Listening();

        await using Stream stream = await PushTransport.ConnectAsync(
            [IPAddress.Loopback], Port(listener), TestContext.Current.CancellationToken);

        using TcpClient arrived = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);

        Assert.True(arrived.Connected);
    }

    [Fact]
    public async Task An_address_that_refuses_gives_way_to_the_next()
    {
        // Listening on IPv4 only, so the IPv6 address of the same machine has
        // nobody behind it — or, on a machine without IPv6, cannot be tried at
        // all. Either way the next address is the one that answers.
        using var listener = Listening();

        await using Stream stream = await PushTransport.ConnectAsync(
            [IPAddress.IPv6Loopback, IPAddress.Loopback], Port(listener), TestContext.Current.CancellationToken);

        using TcpClient arrived = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);

        Assert.True(arrived.Connected);
    }

    [Fact]
    public async Task When_no_address_answers_the_send_fails_rather_than_hangs()
    {
        // Listening on IPv4 only, as above: over IPv6 the same port has nobody
        // behind it, and the listener holds the port for as long as this runs.
        using var listener = Listening();

        await Assert.ThrowsAnyAsync<SocketException>(
            () => PushTransport.ConnectAsync([IPAddress.IPv6Loopback], Port(listener), TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<IOException>(
            () => PushTransport.ConnectAsync([], Port(listener), TestContext.Current.CancellationToken));
    }
}
