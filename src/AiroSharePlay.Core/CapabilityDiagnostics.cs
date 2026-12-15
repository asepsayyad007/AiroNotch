using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AiroSharePlay.Core;

public sealed record FeatureCapabilityStatus(
    string Id,
    string Name,
    string StatusText,
    bool IsSupported,
    bool IsLimited,
    string Detail);

public sealed record SystemCapabilityReport(
    FeatureCapabilityStatus AirDrop,
    FeatureCapabilityStatus NearbyShare,
    FeatureCapabilityStatus AirPlay,
    FeatureCapabilityStatus Chromecast)
{
    public IReadOnlyList<FeatureCapabilityStatus> All => [AirDrop, NearbyShare, AirPlay, Chromecast];
    public bool HasAnyUnsupported => All.Any(x => !x.IsSupported);
}

/// <summary>
/// Performs a quick startup and on-demand capability check across AirDrop hardware,
/// LAN/Wi-Fi adapters for Nearby Share, AirPlay bridge runtime, and Chromecast readiness.
/// </summary>
public static class CapabilityDiagnostics
{
    public static SystemCapabilityReport Evaluate(WifiCompatibilityReport? wifiReport = null)
    {
        var report = wifiReport ?? WifiCompatibility.ScanSystem();

        // 1. AirDrop
        FeatureCapabilityStatus airDrop = report.OverallLevel switch
        {
            WifiSupportLevel.Supported => new(
                "airdrop", "Apple · AirDrop", "Supported", true, false,
                $"{report.Headline} — On-Demand AirDrop mode (pauses Wi-Fi while active for stability)."),
            WifiSupportLevel.SupportedLimited => new(
                "airdrop", "Apple · AirDrop", "Limited (On-Demand)", true, true,
                string.IsNullOrWhiteSpace(report.Headline) ? "On-Demand mode only." : report.Headline),
            _ => new(
                "airdrop", "Apple · AirDrop", "Unsupported", false, false,
                string.IsNullOrWhiteSpace(report.Headline)
                    ? "Wi-Fi chipset does not support Apple AWDL AirDrop."
                    : report.Headline),
        };

        // 2. Android Nearby Share (requires active IPv4 LAN/Wi-Fi adapter or Bluetooth)
        var lanIp = AirPlayEngine.FindPrimaryLanIpv4();
        bool hasQuickShareExe = RuntimeLocator.FindQuickShareExe() is not null;
        bool hasUpLan = !string.IsNullOrWhiteSpace(lanIp) && NetworkInterface.GetAllNetworkInterfaces()
            .Any(n => n.OperationalStatus == OperationalStatus.Up &&
                      n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet);
        FeatureCapabilityStatus nearby = !hasQuickShareExe
            ? new("quickshare", "Android · Nearby Share", "Unavailable", false, false, "Quick Share engine binary missing.")
            : hasUpLan
                ? new("quickshare", "Android · Nearby Share", "Ready", true, false, $"Ready on LAN ({lanIp}) & Bluetooth.")
                : new("quickshare", "Android · Nearby Share", "Needs Wi-Fi/LAN", false, true, "Connect to a Wi-Fi or LAN network to discover Android devices.");

        // 3. Apple AirPlay
        bool hasAirPlay = RuntimeLocator.FindPython() is not null && RuntimeLocator.FindAirPlayBridge() is not null;
        FeatureCapabilityStatus airPlay = !hasAirPlay
            ? new("airplay", "Apple · AirPlay", "Unavailable", false, false, "Bundled Python / airplay-bridge runtime missing.")
            : hasUpLan
                ? new("airplay", "Apple · AirPlay", "Ready", true, false, $"Screen Mirroring & Audio ready ({lanIp}).")
                : new("airplay", "Apple · AirPlay", "Ready (Needs Wi-Fi)", true, true, "Connect Wi-Fi/LAN for iPhone mirroring.");

        // 4. Android Chromecast
        FeatureCapabilityStatus cast = hasUpLan
            ? new("chromecast", "Android · Chromecast", "Ready (In Nearby Mode)", true, false, $"CastV2 & LAN Web Mirror ready on {lanIp}:8009.")
            : new("chromecast", "Android · Chromecast", "Needs Wi-Fi/LAN", false, true, "Connect to a Wi-Fi network and enable in Nearby Share mode.");

        return new SystemCapabilityReport(airDrop, nearby, airPlay, cast);
    }
}
