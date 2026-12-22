using System.Diagnostics;
using System.Net.NetworkInformation;
using Windows.Networking.Connectivity;

namespace CydStats;

public sealed class NetworkMeter
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    string? previousId;
    TimeSpan previousTime;
    long previousRx, previousTx;

    static Guid? InternetAdapter()
    {
        try { return NetworkInformation.GetInternetConnectionProfile()?.NetworkAdapter?.NetworkAdapterId; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public (double? Rx, double? Tx) Poll()
    {
        try
        {
            var active = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToArray();
            // Count one interface even when a VPN and its physical link carry the same data.
            var preferred = InternetAdapter();
            var nic = active.FirstOrDefault(n => Guid.TryParse(n.Id, out var id) && id == preferred)
                ?? active.FirstOrDefault(n => n.GetIPProperties().GatewayAddresses.Count > 0)
                ?? active.FirstOrDefault();
            if (nic != null)
            {
                var counters = nic.GetIPStatistics();
                return Update(nic.Id, counters.BytesReceived, counters.BytesSent, clock.Elapsed,
                    nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? nic.Speed : 0);
            }
        }
        catch (NetworkInformationException) { }
        previousId = null;
        return default;
    }

    public (double? Rx, double? Tx) Update(string id, long rx, long tx, TimeSpan time, long ethernetBitsPerSecond)
    {
        double seconds = (time - previousTime).TotalSeconds;
        bool same = previousId == id;
        // A delayed sender tick can be followed immediately by another tick.
        // Let that traffic accumulate until the next meaningful interval.
        if (same && seconds < 0.5) return default;

        double? Rate(long current, long previous)
        {
            if (!same || previous < 0 || current < previous) return null;
            double bytes = (current - previous) / seconds;
            // Discard discontinuities instead of reporting a synthetic peak at link speed.
            if (ethernetBitsPerSecond > 0 && bytes * 8 > ethernetBitsPerSecond) return null;
            return bytes <= 1e12 ? bytes : null;
        }

        var result = (Rate(rx, previousRx), Rate(tx, previousTx));
        (previousId, previousRx, previousTx, previousTime) = (id, rx, tx, time);
        return result;
    }
}
