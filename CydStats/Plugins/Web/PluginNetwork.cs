using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace CydStats;

static class PluginNetwork
{
    static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");
    static readonly IPNetwork[] Reserved = Array.ConvertAll(new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
        "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16",
        "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
        "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20"
    }, IPNetwork.Parse);

    public static bool IsPublic(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6 &&
            (address.IsIPv4MappedToIPv6 || address.ScopeId != 0 || !GlobalV6.Contains(address))) return false;
        return !Reserved.Any(block => block.Contains(address));
    }

    public static async Task<IPAddress[]> Resolve(string host, CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(host + ".", token);
        var local = NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address);
        return addresses.Intersect(local).Any() ? [] : addresses;
    }

    public static async ValueTask<Stream> Connect(IPAddress[] addresses, CancellationToken token)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(addresses, 443, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
