using System.Net;
using System.Net.Sockets;

namespace Shifter.Application.Features.Push;

/// <summary>Where a browser notification may go. One rule, asked when a subscription is stored and again each time it is used.</summary>
public static class PushEndpointRules
{
    /// <summary>The longest address kept, in characters and so in bytes, since it is ASCII. The ones browsers hand out run to a few hundred; the column also carries a unique index, and Postgres refuses an entry past about 2 700 bytes.</summary>
    public const int MaxLength = 2048;

    /// <summary>How many browsers one person is told things on. Each is a request the scheduler makes on every pass, for everybody's notifications in turn.</summary>
    public const int MaxPerUser = 10;

    /// <summary>The push services of the browsers that speak Web Push: Chrome and everything built on it, and Chrome's pre-release channels.</summary>
    private static readonly string[] Hosts =
    [
        "fcm.googleapis.com",
        "jmt17.google.com",
    ];

    /// <summary>Services that name a machine in front of their own domain: Firefox, Edge on Windows, Safari on a Mac and web apps on an iPhone. Apple asks for every subdomain to be allowed, not one name.</summary>
    private static readonly string[] Domains =
    [
        ".push.services.mozilla.com",
        ".notify.windows.com",
        ".push.apple.com",
    ];

    /// <summary>What an address on the open internet is not: this machine, a private network, a link, a carrier's inside, a range kept for documents or tests, a group.</summary>
    private static readonly IPNetwork[] NotPublic4 =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"),
        IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"),
    ];

    /// <summary>Every address handed out to the open internet over IPv6 so far.</summary>
    private static readonly IPNetwork Global6 = IPNetwork.Parse("2000::/3");

    /// <summary>The parts of that block which are something else: protocol assignments, documentation, and 6to4, which is an IPv4 address in other clothes.</summary>
    private static readonly IPNetwork[] NotPublic6 =
    [
        IPNetwork.Parse("2001::/23"),
        IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("2002::/16"),
        IPNetwork.Parse("3fff::/20"),
    ];

    /// <summary>Whether this is the address of a push service: https on its usual port, to one of the names above.</summary>
    public static bool IsAllowed(string? endpoint)
    {
        if (string.IsNullOrEmpty(endpoint) || endpoint.Length > MaxLength) return false;

        // Printable ASCII and nothing else, which is all a browser ever hands
        // out: its address comes already escaped. So the length above is a
        // length in bytes as well, and Uri is left nothing to tidy away or to
        // trip over: it drops blanks at either end before it reads the rest,
        // and a host in another alphabet it can accept and then fail to name.
        if (endpoint.Any(letter => letter <= ' ' || letter >= 0x7f)) return false;

        // The two readings the sender itself takes of it: the push library
        // refuses what is not well formed, and the connection goes to whatever
        // host Uri finds in it.
        if (!Uri.IsWellFormedUriString(endpoint, UriKind.Absolute)) return false;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) return false;

        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return false;
        if (uri.UserInfo.Length > 0) return false;

        // A name, never a number: the names are what is known about a service.
        if (uri.HostNameType != UriHostNameType.Dns) return false;

        var host = uri.IdnHost;

        return Hosts.Contains(host, StringComparer.OrdinalIgnoreCase)
            || Domains.Any(domain =>
                host.Length > domain.Length && host.EndsWith(domain, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The host of an address, for a log line. The rest of it is the key to somebody's browser and is not written down.</summary>
    public static string HostOf(string? endpoint)
        => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri.Host : "?";

    /// <summary>Whether an address is one on the open internet.</summary>
    public static bool IsPublic(IPAddress address)
    {
        // An IPv4 address written as an IPv6 one is judged as what it is.
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => !NotPublic4.Any(network => network.Contains(address)),
            AddressFamily.InterNetworkV6 =>
                Global6.Contains(address) && !NotPublic6.Any(network => network.Contains(address)),
            _ => false,
        };
    }
}
