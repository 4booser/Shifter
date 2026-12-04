using System.Net;
using System.Net.Sockets;

using Microsoft.AspNetCore.Http;

namespace Shifter.Application.Common.Http;

public static class ClientAddress
{
    /// <summary>Where a request comes from, as the limits count it. An IPv6 network hands one subscriber a whole /64, and anybody on it can take a fresh address for every request, so the /64 is what is counted.</summary>
    public static string Of(HttpContext context)
    {
        IPAddress? address = context.Connection.RemoteIpAddress;

        if (address is null) return "unknown";

        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4().ToString();

        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();

        byte[] network = address.GetAddressBytes();

        Array.Clear(network, 8, 8);

        return $"{new IPAddress(network)}/64";
    }
}
