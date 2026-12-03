using System.Net;
using System.Net.Sockets;

namespace Shifter.Application.Features.Push;

/// <summary>The connection a browser notification leaves over: to a push service on the open internet, exactly where it was asked to go.</summary>
public static class PushTransport
{
    /// <summary>The longest one send may take, start to finish. The scheduler goes through every subscription in turn, so an address that never answers holds up everybody behind it for this long and no longer.</summary>
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    /// <summary>A push service picks up at once. Past this the address is treated as not answering.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>A push service answers with a status and, at most, a line of explanation.</summary>
    private const int MaxAnswerBytes = 64 * 1024;

    /// <summary>The client a notification is sent with: over the connection below, and for no longer than a send may take.</summary>
    /// <param name="transport">Stands where the push services are, for a test. Left out, the client connects for itself.</param>
    public static HttpClient CreateClient(HttpMessageHandler? transport = null)
        => new(transport ?? CreateHandler())
        {
            Timeout = SendTimeout,
            MaxResponseContentBufferSize = MaxAnswerBytes,
        };

    /// <param name="resolve">Finds the addresses behind a name. The system resolver, unless a test stands in for it.</param>
    public static SocketsHttpHandler CreateHandler(
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        resolve ??= static (host, ct) => Dns.GetHostAddressesAsync(host, ct);

        return new SocketsHttpHandler
        {
            // A push service answers where it was asked. Being sent on to
            // another address is not an answer the sender acts on.
            AllowAutoRedirect = false,

            // Straight to the address that was looked at: through a proxy it
            // would be the proxy connecting, after a lookup of its own.
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = ConnectTimeout,

            // The sender lives as long as the process. Without this so would a
            // connection, and with it the answer one lookup once gave.
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),

            ConnectCallback = async (context, ct) =>
            {
                var host = context.DnsEndPoint.Host;
                var addresses = await resolve(host, ct);

                // All of them or none: a name that answers with anything else
                // is not the service it is taken for.
                if (addresses.Length == 0 || !addresses.All(PushEndpointRules.IsPublic))
                    throw new IOException($"{host} does not resolve to a public address.");

                return await ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            },
        };
    }

    /// <summary>Connects to the first address that answers. To the addresses themselves, never the name again: a second lookup may not say what the first did.</summary>
    public static async Task<Stream> ConnectAsync(IPAddress[] addresses, int port, CancellationToken ct)
    {
        Exception? refusal = null;

        foreach (var address in addresses)
        {
            Socket? socket = null;

            try
            {
                socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

                await socket.ConnectAsync(new IPEndPoint(address, port), ct);

                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception)
            {
                socket?.Dispose();

                if (exception is OperationCanceledException) throw;

                // A machine with no IPv6 route fails here on a service's IPv6
                // address and reaches it over the next one.
                refusal = exception;
            }
        }

        throw refusal ?? new IOException("There was no address to connect to.");
    }
}
