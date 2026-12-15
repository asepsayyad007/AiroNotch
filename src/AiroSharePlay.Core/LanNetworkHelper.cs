using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AiroSharePlay.Core;

public readonly record struct LanInterfaceAddress(
    IPAddress Address,
    int PrefixLength,
    int InterfaceIndex,
    bool HasGateway,
    int Priority);

public sealed record NetworkRouteInfo(
    string TransportKind,
    string WifiSsid,
    string PrimaryIp,
    string WifiIp,
    string EthernetIp,
    string PrimaryAdapterName);

public sealed record NetworkSwitchEvent(
    string Headline,
    string Subtitle,
    string FromLabel,
    string ToLabel);

/// <summary>
/// Discovers active local IPv4 LAN interfaces in deterministic priority order
/// (Concurrent Wi-Fi TAP &gt; Windows Wi-Fi &gt; Ethernet) while filtering out
/// VPN, VM, loopback, and APIPA adapters.
/// </summary>
public static class LanNetworkHelper
{
    static readonly string[] ExcludedMarkers =
    [
        "awdl", "tap-windows", "wintun", "vethernet", "hyper-v",
        "vmware", "virtualbox", "zerotier", "tailscale", "wireguard",
        "nordlynx", "wsl", "npcap", "bluetooth", "remote ndis", "loopback",
    ];

    readonly record struct InterfaceCandidate(
        LanInterfaceAddress Addr,
        bool IsWifi,
        bool IsEthernet,
        string AdapterName);

    static List<InterfaceCandidate> EnumerateValidCandidates(bool requireGateway)
    {
        var results = new List<InterfaceCandidate>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                bool isNekoTap = ni.Name.Equals("nekodrop", StringComparison.OrdinalIgnoreCase);
                if (!isNekoTap)
                {
                    var label = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                    if (ExcludedMarkers.Any(label.Contains)) continue;
                }

                var props = ni.GetIPProperties();
                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !g.Address.Equals(IPAddress.Any));
                if (requireGateway && !hasGateway) continue;

                bool isWifi = isNekoTap || ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                bool isEthernet = !isWifi && ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.FastEthernetFx;

                int adapterRank = isNekoTap ? 0 : isWifi ? 1 : isEthernet ? 2 : 3;

                int ifIndex = 0;
                try { ifIndex = props.GetIPv4Properties()?.Index ?? 0; } catch { }

                int priority = (hasGateway ? 0 : 10) + adapterRank;

                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var bytes = ua.Address.GetAddressBytes();
                    if (bytes[0] == 0 || bytes[0] >= 224 || bytes[0] == 127) continue;
                    if (bytes[0] == 169 && bytes[1] == 254) continue;
                    int prefix = ua.PrefixLength is >= 1 and <= 32 ? ua.PrefixLength : 24;
                    results.Add(new InterfaceCandidate(
                        new LanInterfaceAddress(ua.Address, prefix, ifIndex, hasGateway, priority),
                        isWifi,
                        isEthernet,
                        string.IsNullOrWhiteSpace(ni.Description) ? ni.Name : ni.Description));
                }
            }
        }
        catch { }
        return results;
    }

    public static IReadOnlyList<LanInterfaceAddress> GetLanAddresses(bool requireGateway = false) =>
        EnumerateValidCandidates(requireGateway)
            .Select(c => c.Addr)
            .OrderBy(r => r.Priority)
            .GroupBy(r => r.Address)
            .Select(g => g.First())
            .ToList();

    public static IPAddress? GetPrimaryIpv4() =>
        GetLanAddresses(requireGateway: true).FirstOrDefault().Address
        ?? GetLanAddresses(requireGateway: false).FirstOrDefault().Address;

    public static NetworkRouteInfo InspectActiveRoute(string? currentWifiSsid = null)
    {
        var candidates = EnumerateValidCandidates(requireGateway: true);
        if (candidates.Count == 0)
            candidates = EnumerateValidCandidates(requireGateway: false);

        var ordered = candidates.OrderBy(c => c.Addr.Priority).ToList();
        var primary = ordered.FirstOrDefault();
        var wifi = ordered.FirstOrDefault(c => c.IsWifi);
        var eth = ordered.FirstOrDefault(c => c.IsEthernet);

        string wifiIp = wifi.Addr.Address?.ToString() ?? "";
        string ethIp = eth.Addr.Address?.ToString() ?? "";
        string primaryIp = primary.Addr.Address?.ToString() ?? "";
        string ssid = !string.IsNullOrEmpty(wifiIp) ? (currentWifiSsid ?? "").Trim() : "";

        string transport = (!string.IsNullOrEmpty(wifiIp), !string.IsNullOrEmpty(ethIp)) switch
        {
            (true, true) => "Wi-Fi + Ethernet",
            (true, false) => "Wi-Fi",
            (false, true) => "Ethernet",
            _ => string.IsNullOrEmpty(primaryIp) ? "Offline" : "LAN",
        };

        return new NetworkRouteInfo(
            transport,
            ssid,
            primaryIp,
            wifiIp,
            ethIp,
            primary.AdapterName ?? "");
    }

    public static string FormatRouteLabel(NetworkRouteInfo r)
    {
        if (r.TransportKind == "Offline" || string.IsNullOrEmpty(r.PrimaryIp))
            return "Offline (No active LAN)";
        if (r.TransportKind == "Wi-Fi")
        {
            var net = string.IsNullOrWhiteSpace(r.WifiSsid) ? "Wi-Fi" : $"Wi-Fi ({r.WifiSsid})";
            return $"{net} · {r.PrimaryIp}";
        }
        if (r.TransportKind == "Ethernet")
            return string.IsNullOrWhiteSpace(r.PrimaryAdapterName)
                ? $"Ethernet · {r.EthernetIp}"
                : $"Ethernet ({r.PrimaryAdapterName}) · {r.EthernetIp}";
        if (r.TransportKind == "Wi-Fi + Ethernet")
        {
            var wifiPart = string.IsNullOrWhiteSpace(r.WifiSsid) ? $"Wi-Fi {r.WifiIp}" : $"Wi-Fi ({r.WifiSsid}) {r.WifiIp}";
            return $"{wifiPart} + Ethernet {r.EthernetIp}";
        }
        return $"{r.TransportKind} · {r.PrimaryIp}";
    }

    public static NetworkSwitchEvent? ClassifyRouteSwitch(NetworkRouteInfo previous, NetworkRouteInfo current)
    {
        if (current.TransportKind == "Offline" || previous.TransportKind == "Offline")
            return null;

        bool prevHasEth = !string.IsNullOrEmpty(previous.EthernetIp);
        bool currHasEth = !string.IsNullOrEmpty(current.EthernetIp);
        bool prevHasWifi = !string.IsNullOrEmpty(previous.WifiIp);
        bool currHasWifi = !string.IsNullOrEmpty(current.WifiIp);

        string fromLabel = FormatRouteLabel(previous);
        string toLabel = FormatRouteLabel(current);

        // Switched between two different Wi-Fi SSIDs
        if (prevHasWifi && currHasWifi &&
            !string.IsNullOrWhiteSpace(previous.WifiSsid) &&
            !string.IsNullOrWhiteSpace(current.WifiSsid) &&
            !string.Equals(previous.WifiSsid, current.WifiSsid, StringComparison.OrdinalIgnoreCase))
        {
            return new NetworkSwitchEvent(
                "Switched Wi-Fi Network",
                $"Connected to \"{current.WifiSsid}\" over previous Wi-Fi.",
                fromLabel,
                toLabel);
        }

        // Switched from Wi-Fi -> Ethernet (or plugged Ethernet in over Wi-Fi)
        if (!prevHasEth && currHasEth && prevHasWifi)
        {
            return currHasWifi
                ? new NetworkSwitchEvent(
                    "Ethernet Active · Dual LAN Ready",
                    "Ethernet connected over active Wi-Fi — services rebound live.",
                    fromLabel,
                    toLabel)
                : new NetworkSwitchEvent(
                    "Switched from Wi-Fi to Ethernet",
                    "All sharing & mirroring services switched live to Ethernet.",
                    fromLabel,
                    toLabel);
        }

        // Switched from Ethernet -> Wi-Fi (or unplugged Ethernet while on Wi-Fi)
        if (prevHasEth && !currHasEth && currHasWifi)
        {
            return new NetworkSwitchEvent(
                "Switched from Ethernet to Wi-Fi",
                "All sharing & mirroring services switched live to Wi-Fi.",
                fromLabel,
                toLabel);
        }

        // Ethernet connected while previously pure Wi-Fi unavailable or IP subnet changed cleanly
        if (!string.Equals(previous.PrimaryIp, current.PrimaryIp, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(previous.PrimaryIp) &&
            !string.IsNullOrEmpty(current.PrimaryIp))
        {
            return new NetworkSwitchEvent(
                $"Network Switched · {current.TransportKind}",
                "Local LAN address changed — active services repaired without restart.",
                fromLabel,
                toLabel);
        }

        return null;
    }
}
