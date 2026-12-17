using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace AiroSharePlay.Core;

public sealed record ParsedWifiNetwork(
    string Ssid,
    int Dbm,
    string BarsGlyph,
    string Security,
    string SecurityText,
    bool Open,
    bool Saved,
    bool Auto,
    bool Connected);

public sealed record ParsedKnownNetwork(
    string Ssid,
    bool Auto,
    bool Hidden,
    bool Connected);

public sealed record ParsedWifiState(
    string Radio,
    string Mode,
    string EffectiveMode,
    string ConcurrentFallback,
    bool StationRetained,
    string Ssid,
    string WifiStatus,
    string SecurityText,
    string StationTapId,
    string IpAddress,
    string Gateway,
    bool Scanning,
    string WifiError,
    bool CardCannotKeepWifi,
    IReadOnlyList<ParsedWifiNetwork> Networks,
    IReadOnlyList<ParsedKnownNetwork> KnownNetworks);

public static class WifiStateParser
{
    public static string SignalBarsGlyph(int dbm) => dbm switch
    {
        >= -55 => "\uE701",
        >= -67 => "\uE874",
        >= -78 => "\uE873",
        _ => "\uE872",
    };

    public static string SecurityText(string s) => (s ?? "") switch
    {
        "open" => "Open",
        "wpa2-psk" => "WPA2",
        "wpa2/3-psk" => "WPA2/WPA3",
        "wpa3-sae" => "WPA3",
        "owe" => "OWE",
        "802.1x" => "802.1X Enterprise",
        "wep" => "WEP",
        _ => s ?? "",
    };

    public static string FormatUnsupportedNetworkReason(string code) => (code ?? "") switch
    {
        "tkip-group" => "Unsupported router cipher (TKIP group cipher)",
        "firmware-sta-fault" => "Concurrent Wi-Fi crashed card firmware on this router — using On-Demand to keep internet online",
        "24ghz-only" => "2.4 GHz network requires On-Demand mode on this card",
        "enterprise" => "WPA2/WPA3 Enterprise (802.1X) needs On-Demand mode",
        "no-ccmp" => "Requires CCMP encryption",
        "wep-or-wpa" => "Legacy WEP / WPA1 is not supported",
        _ => code ?? "",
    };

    public static string FormatWifiError(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        if (raw == "needs concurrent mode")
            return "Switch AirDrop to Concurrent Wi-Fi mode to join networks here.";
        const string prefix = "unsupported-network:";
        if (raw.StartsWith(prefix, StringComparison.Ordinal))
            return $"{FormatUnsupportedNetworkReason(raw[prefix.Length..])}. Switch AirDrop to On-Demand to let Windows manage Wi-Fi.";
        return raw;
    }

    public static (string Ip, string Gateway) ReadStationAddress(string? tapId, bool windowsFallback = false)
    {
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                bool match = tapId is { Length: > 0 }
                    ? (Guid.TryParse(tapId, out var target) && Guid.TryParse(n.Id, out var id) && id == target)
                    : (n.Name.Equals("nekodrop", StringComparison.OrdinalIgnoreCase) ||
                       n.Name.Equals("AiroNotch", StringComparison.OrdinalIgnoreCase) ||
                       n.Name.Equals("AiroSharePlay", StringComparison.OrdinalIgnoreCase) ||
                       (windowsFallback && n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211));
                if (!match) continue;
                var props = n.GetIPProperties();
                var ip = props.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                                         !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    ?.Address.ToString() ?? "";
                var gw = props.GatewayAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    ?.Address.ToString() ?? "";
                if (!string.IsNullOrEmpty(ip)) return (ip, gw);
            }
        }
        catch { }
        return ("", "");
    }

    public static string QueryWindowsWifiSsid()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            if (p is null) return "";
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(1500);
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.Trim();
                if (!line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase)) continue;
                int colon = line.IndexOf(':');
                if (colon > 0)
                {
                    var val = line[(colon + 1)..].Trim();
                    if (!string.IsNullOrEmpty(val)) return val;
                }
            }
        }
        catch { }
        return "";
    }

    public static ParsedWifiState Parse(JsonObject? o, string? windowsSsidFallback = null)
    {
        if (o is null)
        {
            var (winIp, winGw) = ReadStationAddress(null, windowsFallback: true);
            return new ParsedWifiState(
                Radio: "", Mode: "", EffectiveMode: "", ConcurrentFallback: "", StationRetained: false,
                Ssid: windowsSsidFallback ?? "", WifiStatus: string.IsNullOrEmpty(windowsSsidFallback) ? "" : "connected",
                SecurityText: "", StationTapId: "", IpAddress: winIp, Gateway: winGw,
                Scanning: false, WifiError: "", CardCannotKeepWifi: false,
                Networks: [], KnownNetworks: []);
        }

        var radio = (string?)o["radio"] ?? "";
        var mode = (string?)o["mode"] ?? "";
        var effectiveMode = (string?)o["effectiveMode"] ?? "";
        var concurrentFallback = (string?)o["concurrentFallback"] ?? "";
        var stationRetained = (bool?)o["stationRetained"] == true;
        var ssid = (string?)o["ssid"] ?? "";
        var wifi = (string?)o["wifi"] ?? "";
        var stationTapId = (string?)o["stationTapId"] ?? "";
        var scanning = (bool?)o["scanning"] ?? false;
        var wifiError = FormatWifiError((string?)o["wifiError"] ?? "");
        if (string.IsNullOrWhiteSpace(wifiError) && radio == "error")
            wifiError = (string?)o["detail"] ?? "";
        bool cardCannotKeep = mode == "concurrent" && effectiveMode == "ondemand" && string.IsNullOrEmpty(concurrentFallback);

        bool connected = wifi == "connected";
        var networks = new List<ParsedWifiNetwork>();
        if (o["networks"] is JsonArray netArr)
        {
            foreach (var item in netArr.OfType<JsonObject>())
            {
                var nSsid = (string?)item["ssid"] ?? "";
                if (string.IsNullOrEmpty(nSsid)) continue;
                var dbm = (int?)item["dbm"] ?? -90;
                var sec = (string?)item["security"] ?? "";
                networks.Add(new ParsedWifiNetwork(
                    Ssid: nSsid,
                    Dbm: dbm,
                    BarsGlyph: SignalBarsGlyph(dbm),
                    Security: sec,
                    SecurityText: SecurityText(sec),
                    Open: sec is "open" or "owe",
                    Saved: (bool?)item["saved"] ?? false,
                    Auto: (bool?)item["auto"] ?? false,
                    Connected: ((bool?)item["connected"] ?? false) || (connected && nSsid == ssid)));
            }
        }

        var known = new List<ParsedKnownNetwork>();
        if (o["known"] is JsonArray knownArr)
        {
            foreach (var item in knownArr.OfType<JsonObject>())
            {
                var kSsid = (string?)item["ssid"] ?? "";
                if (string.IsNullOrEmpty(kSsid)) continue;
                known.Add(new ParsedKnownNetwork(
                    Ssid: kSsid,
                    Auto: (bool?)item["auto"] ?? true,
                    Hidden: (bool?)item["hidden"] ?? false,
                    Connected: connected && kSsid == ssid));
            }
        }

        string resolvedSsid = ssid;
        string resolvedStatus = wifi;
        if (string.IsNullOrEmpty(resolvedSsid) && !string.IsNullOrEmpty(windowsSsidFallback) &&
            (radio != "on" || effectiveMode == "ondemand"))
        {
            resolvedSsid = windowsSsidFallback;
            resolvedStatus = "windows";
        }

        var secText = networks.FirstOrDefault(n => n.Ssid == resolvedSsid)?.SecurityText ?? "";
        var (ip, gw) = ReadStationAddress(
            string.IsNullOrEmpty(stationTapId) ? null : stationTapId,
            windowsFallback: resolvedStatus == "windows");

        return new ParsedWifiState(
            Radio: radio,
            Mode: mode,
            EffectiveMode: effectiveMode,
            ConcurrentFallback: concurrentFallback,
            StationRetained: stationRetained,
            Ssid: resolvedSsid,
            WifiStatus: resolvedStatus,
            SecurityText: secText,
            StationTapId: stationTapId,
            IpAddress: ip,
            Gateway: gw,
            Scanning: scanning,
            WifiError: wifiError,
            CardCannotKeepWifi: cardCannotKeep,
            Networks: networks,
            KnownNetworks: known);
    }
}
