using System.Net;
using System.Net.Sockets;

namespace Pennywise.Model;

public static class PrivateAddress
{
    private static readonly IPNetwork[] Networks =
    [
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("::1/128"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("fc00::/7"),
        IPNetwork.Parse("fe80::/10"),
    ];

    /// <summary>Only 127.0.0.0/8, ::1, 10/8, 172.16/12, 192.168/16, 100.64/10 (Tailscale), fc00::/7 and fe80::/10.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        var plain = address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6
            ? address.MapToIPv4()
            : address;
        return Networks.Any(network => network.Contains(plain));
    }
}
