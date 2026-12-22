using System.Net;
using System.Net.Sockets;

namespace Laundry.BuildingBlocks.Api.RateLimiting;

public static class RateLimitKey
{
    public const string Unknown = "unknown";

    // IPv4 as is. IPv6 is cut to its /64 prefix, because one subscriber usually owns a whole
    // /64 and could otherwise pick a new address for every request.
    public static string For(IPAddress? address)
    {
        if (address is null)
        {
            return Unknown;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes).ToString() + "/64";
    }
}
