using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Windows.Devices.Radios;

namespace AiroSharePlay.Core;

/// <summary>
/// Full native Windows Wi-Fi fallback manager (netsh wlan + wlanapi.dll WlanScan) used whenever
/// the AiroSharePlay kernel station isn't running (On-Demand mode, Quick Share mode, or Radio Off),
/// ensuring Scan / Connect / Password / Hidden / Forget / Auto-join work in every mode.
/// </summary>
public static class WindowsWifiManager
{
    [DllImport("wlanapi.dll")]
    static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport("wlanapi.dll")]
    static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport("wlanapi.dll")]
    static extern int WlanScan(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr dot11Ssid, IntPtr ieData, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern void WlanFreeMemory(IntPtr memory);

    public static async Task<bool> CheckSystemWifiRadioOnAsync(CancellationToken ct = default)
    {
        try
        {
            var radios = await Radio.GetRadiosAsync().AsTask(ct).ConfigureAwait(false);
            var wf = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
            if (wf is not null)
                return wf.State == RadioState.On;
        }
        catch { }

        try
        {
            var ifaceOut = RunNetsh("wlan show interfaces");
            if (ifaceOut.Contains("Software Off", StringComparison.OrdinalIgnoreCase) ||
                ifaceOut.Contains("Hardware Off", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        catch { }
        return true;
    }

    public static async Task<bool> SetSystemWifiRadioOnAsync(bool turnOn, CancellationToken ct = default)
    {
        try
        {
            await Radio.RequestAccessAsync().AsTask(ct).ConfigureAwait(false);
            var radios = await Radio.GetRadiosAsync().AsTask(ct).ConfigureAwait(false);
            var wf = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
            if (wf is null) return false;
            var res = await wf.SetStateAsync(turnOn ? RadioState.On : RadioState.Off).AsTask(ct).ConfigureAwait(false);
            return res == RadioAccessStatus.Allowed && wf.State == (turnOn ? RadioState.On : RadioState.Off);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<ParsedWifiState> ScanAsync()
    {
        TriggerNativeWlanScan();
        await Task.Delay(950);
        return await Task.Run(() => QueryState());
    }

    public static void TriggerNativeWlanScan()
    {
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out var handle) != 0) return;
            try
            {
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out var listPtr) != 0 || listPtr == IntPtr.Zero) return;
                try
                {
                    int count = Marshal.ReadInt32(listPtr, 0);
                    // WLAN_INTERFACE_INFO_LIST header is 8 bytes (dwNumberOfItems + dwIndex);
                    // each WLAN_INTERFACE_INFO starts with a 16-byte GUID.
                    for (int i = 0; i < Math.Min(count, 4); i++)
                    {
                        var offset = 8 + i * 532;
                        var bytes = new byte[16];
                        Marshal.Copy(IntPtr.Add(listPtr, offset), bytes, 0, 16);
                        var guid = new Guid(bytes);
                        _ = WlanScan(handle, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    }
                }
                finally
                {
                    WlanFreeMemory(listPtr);
                }
            }
            finally
            {
                _ = WlanCloseHandle(handle, IntPtr.Zero);
            }
        }
        catch { }
    }

    public static ParsedWifiState QueryState(string mode = "", string effectiveMode = "", string radio = "", bool scanning = false)
    {
        var ifaceOut = RunNetsh("wlan show interfaces");
        var connectedSsid = "";
        var ifaceState = "";
        var authRaw = "";
        ParseInterfaceInfo(ifaceOut, out connectedSsid, out ifaceState, out authRaw);

        var profilesOut = RunNetsh("wlan show profiles");
        var savedProfiles = ParseSavedProfiles(profilesOut);
        var networksOut = RunNetsh("wlan show networks mode=bssid");
        var scanned = ParseNetworks(networksOut);
        var scannedSsids = scanned.Select(n => n.Ssid).ToHashSet(StringComparer.Ordinal);

        // Build full profile map (mapping both profile name and declared SSID) without missing >16 profiles
        var knownList = new List<ParsedKnownNetwork>();
        var autoMap = new Dictionary<string, bool>(StringComparer.Ordinal);
        var detailTargets = savedProfiles
            .Where(p => scannedSsids.Contains(p) || p.Contains(' '))
            .Concat(savedProfiles.Take(16))
            .Distinct(StringComparer.Ordinal);
        foreach (var profile in savedProfiles)
            autoMap[profile] = true;
        foreach (var profile in detailTargets)
        {
            var detail = RunNetsh($"wlan show profile name=\"{EscapeArg(profile)}\"");
            bool auto = IsAutoConnectProfile(detail);
            bool hidden = detail.Contains("Connect even if the network is not broadcasting", StringComparison.OrdinalIgnoreCase);
            var profileSsid = ParseProfileSsid(detail) ?? profile;
            autoMap[profileSsid] = auto;
            knownList.Add(new ParsedKnownNetwork(
                Ssid: profileSsid,
                Auto: auto,
                Hidden: hidden,
                Connected: ifaceState == "connected" && string.Equals(profileSsid, connectedSsid, StringComparison.Ordinal)));
        }

        var networkItems = new List<ParsedWifiNetwork>();
        foreach (var net in scanned.OrderByDescending(x => string.Equals(x.Ssid, connectedSsid, StringComparison.Ordinal))
                                     .ThenByDescending(x => x.Dbm))
        {
            bool isConn = ifaceState == "connected" && string.Equals(net.Ssid, connectedSsid, StringComparison.Ordinal);
            bool saved = autoMap.ContainsKey(net.Ssid);
            bool auto = saved && autoMap[net.Ssid];
            var secCode = NormalizeAuthCode(net.Auth, net.Encryption);
            networkItems.Add(new ParsedWifiNetwork(
                Ssid: net.Ssid,
                Dbm: net.Dbm,
                BarsGlyph: WifiStateParser.SignalBarsGlyph(net.Dbm),
                Security: secCode,
                SecurityText: WifiStateParser.SecurityText(secCode),
                Open: secCode is "open" or "owe",
                Saved: saved,
                Auto: auto,
                Connected: isConn));
        }

        var wifiStatus = ifaceState switch
        {
            "connected" when !string.IsNullOrEmpty(connectedSsid) => "connected",
            "associating" or "authenticating" or "discovering" => "connecting",
            _ => "",
        };

        var secText = networkItems.FirstOrDefault(n => n.Connected)?.SecurityText
            ?? (!string.IsNullOrWhiteSpace(authRaw) ? WifiStateParser.SecurityText(NormalizeAuthCode(authRaw, "")) : "");
        var (ip, gw) = WifiStateParser.ReadStationAddress(null, windowsFallback: true);

        return new ParsedWifiState(
            Radio: radio,
            Mode: mode,
            EffectiveMode: effectiveMode,
            ConcurrentFallback: "",
            StationRetained: wifiStatus == "connected",
            Ssid: connectedSsid,
            WifiStatus: wifiStatus,
            SecurityText: secText,
            StationTapId: "",
            IpAddress: ip,
            Gateway: gw,
            Scanning: scanning,
            WifiError: "",
            CardCannotKeepWifi: false,
            Networks: networkItems,
            KnownNetworks: knownList);
    }

    public static async Task<string> ConnectAsync(string ssid, string? password, bool? autoConnect, bool hidden)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return "Network name cannot be empty.";

        return await Task.Run(() =>
        {
            var profiles = ParseSavedProfiles(RunNetsh("wlan show profiles"));
            bool hasSaved = profiles.Contains(ssid, StringComparer.Ordinal);

            if (string.IsNullOrEmpty(password) && !hidden)
            {
                if (hasSaved)
                {
                    if (autoConnect is bool ac)
                        RunNetsh($"wlan set profileparameter name=\"{EscapeArg(ssid)}\" connectionmode={(ac ? "auto" : "manual")}");
                    var (code, output) = RunNetshEx($"wlan connect name=\"{EscapeArg(ssid)}\" ssid=\"{EscapeArg(ssid)}\"");
                    if (code != 0)
                        return string.IsNullOrWhiteSpace(output) ? "Could not connect to network." : output.Trim();
                    Thread.Sleep(1100);
                    return "";
                }

                // Check if open network
                var scanned = ParseNetworks(RunNetsh("wlan show networks mode=bssid"));
                var match = scanned.FirstOrDefault(n => string.Equals(n.Ssid, ssid, StringComparison.Ordinal));
                var secCode = match is null ? "wpa2-psk" : NormalizeAuthCode(match.Auth, match.Encryption);
                if (secCode is not ("open" or "owe"))
                    return "password needed";
            }

            // Build XML profile and apply
            var networks = ParseNetworks(RunNetsh("wlan show networks mode=bssid"));
            var target = networks.FirstOrDefault(n => string.Equals(n.Ssid, ssid, StringComparison.Ordinal));
            string sec = target is null
                ? (string.IsNullOrEmpty(password) ? "open" : "wpa2-psk")
                : NormalizeAuthCode(target.Auth, target.Encryption);

            if (sec is "802.1x" or "wep")
                return "Enterprise / WEP networks must be configured in Windows Settings.";

            bool isOpen = sec is "open" or "owe" || string.IsNullOrEmpty(password);
            if (!isOpen && (password!.Length < 8 || password.Length > 63))
                return "Wi-Fi password must be 8 to 63 characters.";

            string authXml = isOpen ? "open" : (sec == "wpa3-sae" ? "WPA3SAE" : "WPA2PSK");
            string encXml = isOpen ? "none" : "AES";
            string connMode = (autoConnect ?? true) ? "auto" : "manual";
            string nonBroadcastXml = hidden ? "\n    <nonBroadcast>true</nonBroadcast>" : "";
            string keyXml = isOpen ? "" : $"""
      <sharedKey>
        <keyType>passPhrase</keyType>
        <protected>false</protected>
        <keyMaterial>{SecurityElement.Escape(password)}</keyMaterial>
      </sharedKey>
""";

            var xml = $"""
<?xml version="1.0"?>
<WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
  <name>{SecurityElement.Escape(ssid)}</name>
  <SSIDConfig>
    <SSID>
      <name>{SecurityElement.Escape(ssid)}</name>
    </SSID>{nonBroadcastXml}
  </SSIDConfig>
  <connectionType>ESS</connectionType>
  <connectionMode>{connMode}</connectionMode>
  <MSM>
    <security>
      <authEncryption>
        <authentication>{authXml}</authentication>
        <encryption>{encXml}</encryption>
        <useOneX>false</useOneX>
      </authEncryption>{keyXml}
    </security>
  </MSM>
</WLANProfile>
""";

            var tmpFile = Path.Combine(Path.GetTempPath(), $"airo_wifi_{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(tmpFile, xml, Encoding.UTF8);
                // Prefer user=all when elevated so LocalSystem (AiroSharePlayService) can also read the profile directly;
                // fall back cleanly to user=current for standard non-admin accounts (vault sync handles the service side).
                var (addCode, addOut) = RunNetshEx($"wlan add profile filename=\"{tmpFile}\" user=all");
                if (addCode != 0)
                    (addCode, addOut) = RunNetshEx($"wlan add profile filename=\"{tmpFile}\" user=current");
                if (addCode != 0)
                    return string.IsNullOrWhiteSpace(addOut) ? "Failed to save Wi-Fi profile." : addOut.Trim();
                var (connCode, connOut) = RunNetshEx($"wlan connect name=\"{EscapeArg(ssid)}\" ssid=\"{EscapeArg(ssid)}\"");
                if (connCode != 0)
                    return string.IsNullOrWhiteSpace(connOut) ? "Failed to connect to Wi-Fi network." : connOut.Trim();
            }
            finally
            {
                try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
            }

            Thread.Sleep(1200);
            ParseInterfaceInfo(RunNetsh("wlan show interfaces"), out var nowSsid, out var nowState, out _);
            if (!string.Equals(nowSsid, ssid, StringComparison.Ordinal) && nowState is not ("connected" or "associating" or "authenticating"))
                return "Could not authenticate — verify the Wi-Fi password and try again.";
            return "";
        });
    }

    /// <summary>
    /// Reads the saved Wi-Fi credential from the current user's Windows profile (never logs secrets).
    /// Handles Windows 11 per-user encrypted profiles that LocalSystem services cannot decrypt directly.
    /// </summary>
    public static bool TryReadProfileSecret(string ssid, out string? passphrase, out bool open, out bool autoConnect, out bool hidden)
    {
        passphrase = null;
        open = false;
        autoConnect = true;
        hidden = false;
        if (string.IsNullOrWhiteSpace(ssid)) return false;
        try
        {
            var detail = RunNetsh($"wlan show profile name=\"{EscapeArg(ssid)}\" key=clear");
            if (string.IsNullOrWhiteSpace(detail) || !detail.Contains("SSID name", StringComparison.OrdinalIgnoreCase))
            {
                // Profile name might differ from SSID (e.g. "SSID 2")
                var match = ParseSavedProfiles(RunNetsh("wlan show profiles"))
                    .FirstOrDefault(p => p.StartsWith(ssid, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(ParseProfileSsid(RunNetsh($"wlan show profile name=\"{EscapeArg(p)}\"")), ssid, StringComparison.Ordinal));
                if (match is null) return false;
                detail = RunNetsh($"wlan show profile name=\"{EscapeArg(match)}\" key=clear");
            }
            if (string.IsNullOrWhiteSpace(detail)) return false;
            autoConnect = IsAutoConnectProfile(detail);
            hidden = detail.Contains("Connect even if the network is not broadcasting", StringComparison.OrdinalIgnoreCase);

            var auth = "";
            var key = "";
            foreach (var raw in detail.Split('\n'))
            {
                var line = raw.Trim();
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var label = line[..colon].Trim();
                var val = line[(colon + 1)..].Trim();
                if (label.Equals("Authentication", StringComparison.OrdinalIgnoreCase)) auth = val;
                else if (label.Equals("Key Content", StringComparison.OrdinalIgnoreCase)) key = val;
            }
            var sec = NormalizeAuthCode(auth, "");
            if (sec is "open" or "owe")
            {
                open = true;
                return true;
            }
            if (!string.IsNullOrEmpty(key))
            {
                passphrase = key;
                return true;
            }
        }
        catch { }
        return false;
    }

    public static Task DisconnectAsync() => Task.Run(() => { _ = RunNetshEx("wlan disconnect"); });

    public static Task ForgetAsync(string ssid) => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(ssid)) return;
        _ = RunNetshEx($"wlan delete profile name=\"{EscapeArg(ssid)}\"");
        var remaining = ParseSavedProfiles(RunNetsh("wlan show profiles"));
        foreach (var profile in remaining)
        {
            if (string.Equals(profile, ssid, StringComparison.Ordinal))
            {
                _ = RunNetshEx($"wlan delete profile name=\"{EscapeArg(profile)}\"");
                continue;
            }
            // Also delete renamed/suffixed profiles (e.g. "MyWifi 2") whose SSID matches
            if (profile.StartsWith(ssid, StringComparison.OrdinalIgnoreCase))
            {
                var detail = RunNetsh($"wlan show profile name=\"{EscapeArg(profile)}\"");
                var profSsid = ParseProfileSsid(detail);
                if (string.Equals(profSsid, ssid, StringComparison.Ordinal))
                    _ = RunNetshEx($"wlan delete profile name=\"{EscapeArg(profile)}\"");
            }
        }
    });

    public static Task SetAutoConnectAsync(string ssid, bool auto) => Task.Run(() =>
    {
        if (!string.IsNullOrWhiteSpace(ssid))
            _ = RunNetshEx($"wlan set profileparameter name=\"{EscapeArg(ssid)}\" connectionmode={(auto ? "auto" : "manual")}");
    });

    static string EscapeArg(string s) => s.Replace("\"", "\\\"");

    static string RunNetsh(string args) => RunNetshEx(args).Output;

    static (int ExitCode, string Output) RunNetshEx(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            });
            if (p is null) return (1, "");
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(3500);
            return (p.ExitCode, output);
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }

    static void ParseInterfaceInfo(string output, out string ssid, out string state, out string auth)
    {
        ssid = "";
        state = "";
        auth = "";
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var val = line[(colon + 1)..].Trim();
            if (key.Equals("State", StringComparison.OrdinalIgnoreCase)) state = val.ToLowerInvariant();
            else if (key.Equals("SSID", StringComparison.OrdinalIgnoreCase)) ssid = val;
            else if (key.Equals("Authentication", StringComparison.OrdinalIgnoreCase)) auth = val;
        }
    }

    static List<string> ParseSavedProfiles(string output)
    {
        var list = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.Contains("All User Profile", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("Current User Profile", StringComparison.OrdinalIgnoreCase))
                continue;
            int colon = line.IndexOf(':');
            if (colon > 0)
            {
                var name = line[(colon + 1)..].Trim();
                if (!string.IsNullOrEmpty(name) && !list.Contains(name, StringComparer.Ordinal))
                    list.Add(name);
            }
        }
        return list;
    }

    static string? ParseProfileSsid(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("SSID name", StringComparison.OrdinalIgnoreCase)) continue;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var val = line[(colon + 1)..].Trim();
            if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                val = val[1..^1];
            if (!string.IsNullOrEmpty(val)) return val;
        }
        return null;
    }

    static bool IsAutoConnectProfile(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Connection mode", StringComparison.OrdinalIgnoreCase))
                return line.Contains("automatically", StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    sealed record ScannedNet(string Ssid, string Auth, string Encryption, int Dbm);

    static List<ScannedNet> ParseNetworks(string output)
    {
        var map = new Dictionary<string, (string Auth, string Enc, int BestDbm)>(StringComparer.Ordinal);
        string curSsid = "";
        string curAuth = "";
        string curEnc = "";
        int bestPct = -1;

        void Flush()
        {
            if (string.IsNullOrWhiteSpace(curSsid)) return;
            int dbm = bestPct >= 0 ? Math.Clamp(-100 + bestPct / 2, -95, -40) : -80;
            if (!map.TryGetValue(curSsid, out var prev) || dbm > prev.BestDbm)
                map[curSsid] = (curAuth, curEnc, dbm);
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                int colon = line.IndexOf(':');
                curSsid = colon > 0 ? line[(colon + 1)..].Trim() : "";
                curAuth = "";
                curEnc = "";
                bestPct = -1;
            }
            else if (line.StartsWith("Authentication", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon > 0) curAuth = line[(colon + 1)..].Trim();
            }
            else if (line.StartsWith("Encryption", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon > 0) curEnc = line[(colon + 1)..].Trim();
            }
            else if (line.StartsWith("Signal", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon > 0)
                {
                    var pctText = line[(colon + 1)..].Trim().TrimEnd('%');
                    if (int.TryParse(pctText, out int pct) && pct > bestPct)
                        bestPct = pct;
                }
            }
        }
        Flush();

        return map.Select(kv => new ScannedNet(kv.Key, kv.Value.Auth, kv.Value.Enc, kv.Value.BestDbm)).ToList();
    }

    public static string NormalizeAuthCode(string auth, string enc)
    {
        var a = (auth ?? "").ToLowerInvariant();
        if (a.Contains("open", StringComparison.Ordinal)) return a.Contains("owe", StringComparison.Ordinal) ? "owe" : "open";
        if (a.Contains("enterprise", StringComparison.Ordinal) || a.Contains("802.1x", StringComparison.Ordinal)) return "802.1x";
        if (a.Contains("wep", StringComparison.Ordinal)) return "wep";
        if (a.Contains("wpa3", StringComparison.Ordinal) && a.Contains("wpa2", StringComparison.Ordinal)) return "wpa2/3-psk";
        if (a.Contains("wpa3", StringComparison.Ordinal)) return "wpa3-sae";
        if (a.Contains("wpa2", StringComparison.Ordinal) || a.Contains("wpa", StringComparison.Ordinal)) return "wpa2-psk";
        return string.IsNullOrWhiteSpace(auth) ? "" : auth;
    }
}
