using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AiroSharePlay.Core;

public sealed record ApprovedBluetoothDevice(
    string Id,
    string Name,
    string Kind, // Phone | Audio | Device
    ulong BluetoothAddress,
    bool IsBle,
    bool AutoConnect = true,
    bool AllowCalls = true,
    bool AllowMessagesAndContacts = true,
    bool AllowNotifications = true,
    bool AllowMediaAndBattery = true,
    DateTimeOffset AddedAtUtc = default);

public sealed class AppSettings
{
    public string DeviceName { get; set; } = Environment.MachineName;
    public string SaveFolder { get; set; } = DefaultSaveFolder();
    public string ServiceId { get; set; } = "";

    // Active Nearby Drop service (single active service at a time: airdrop | quickshare)
    public string ActiveNearbyService { get; set; } = "airdrop";

    // AirDrop (legacy On-Demand exclusive mode by default for maximum stability)
    public bool AirDropEnabled { get; set; } = true;
    public bool AirDropAutoAccept { get; set; }
    public string AirDropMode { get; set; } = "ondemand"; // ondemand | off (legacy exclusive Wi-Fi/AirDrop)
    public bool AirDropOriginalMedia { get; set; } = true;
    public bool PreserveTimestamps { get; set; } = true;

    // Google Quick Share & Android Chromecast (only 1 sharing service active at a time)
    public bool QuickShareEnabled { get; set; } = false;
    public int QuickSharePort { get; set; } = 49495;
    public bool ChromecastEnabled { get; set; } = false;
    public int ChromecastPort { get; set; } = 8009;

    // Hardware check & appearance
    public bool HasRunInitialHardwareCheck { get; set; } = false;
    public bool HasChosenDefaultService { get; set; } = false;
    public bool PhoneLinkPromptHandled { get; set; } = false;

    // Bluetooth auto-reconnect & strict app-only approved device profile
    public bool BluetoothEnabled { get; set; } = true;
    public bool BluetoothAutoConnect { get; set; } = true;
    public bool StrictAppBluetoothProfileOnly { get; set; } = true;
    public List<ApprovedBluetoothDevice> ApprovedBluetoothDevices { get; set; } = [];
    public bool IncomingCallTuneEnabled { get; set; } = true;
    public ulong LastBluetoothAddress { get; set; } = 0;
    public string LastBluetoothName { get; set; } = "";
    public string LastBluetoothId { get; set; } = "";
    public string LastBluetoothKind { get; set; } = "Phone";
    public bool LastBluetoothIsBle { get; set; } = false;

    // AirPlay (off by default; mutually exclusive with Chromecast)
    public bool AirPlayEnabled { get; set; } = false;
    public bool AirPlayAutoOpen { get; set; } = true;
    public bool AirPlaySound { get; set; } = true;
    public bool AirPlayMusic { get; set; } = true;
    public int AirPlayPort { get; set; } = 7000;

    // Appearance
    public string ThemeMode { get; set; } = "Dark"; // System | Dark | Light
    public string IslandTheme { get; set; } = "Obsidian"; // Obsidian | Midnight | Aurora | Ocean | Sunset | FrostLight
    public bool CloseToTray { get; set; } = false;
    public bool DynamicIslandEnabled { get; set; } = true;
    public bool IslandAutoHide { get; set; } = true;
    public bool AutoRepairOnNetworkSwitch { get; set; } = true;
    public bool StartOnWindowsStartup { get; set; } = false;
    public bool ClockUse24Hour { get; set; } = false;
    public bool PrivacyIndicatorsEnabled { get; set; } = true;

    // Wi-Fi Clipboard & Shortcuts
    public bool ClipboardEnabled { get; set; } = true;
    public bool ClipboardAutoCopy { get; set; } = true;
    public bool ClipboardAutoOpenLinks { get; set; } = true;
    public bool ClipboardAutoCapturePc { get; set; } = true;
    public bool ClipboardRequireToken { get; set; }
    public bool ClipboardPinEnabled { get; set; }
    public string ClipboardPin { get; set; } = "";
    public int ClipboardPort { get; set; } = 47890;
    public string ClipboardMdnsHost { get; set; } = "";
    public string ClipboardToken { get; set; } = "";
    public string SendToPcShortcutUrl { get; set; } = "";
    public string CopyFromPcShortcutUrl { get; set; } = "";

    public List<string> EnabledPluginIds { get; set; } = [];
    public Dictionary<string, Dictionary<string, string>> PluginConfigs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultSaveFolder()
    {
        var downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "AiroSharePlay");
        return downloads;
    }
}

public static class SettingsStore
{
    static readonly object SaveLock = new();
    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string DefaultPath => Path.Combine(AppLogger.DataDir, "settings.json");

    public static AppSettings Load(string? path = null)
    {
        var file = path ?? DefaultPath;
        AppSettings? s = null;
        try
        {
            if (File.Exists(file))
                s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), JsonOpts);
        }
        catch (Exception ex)
        {
            AppLogger.Write("settings", $"Load failed ({ex.Message}); using defaults");
        }
        s ??= new AppSettings();
        Normalize(s);
        return s;
    }

    public static void Normalize(AppSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.DeviceName))
            s.DeviceName = Environment.MachineName;
        if (string.IsNullOrWhiteSpace(s.SaveFolder))
            s.SaveFolder = AppSettings.DefaultSaveFolder();
        if (s.ServiceId.Length != 12)
            s.ServiceId = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        if (s.AirPlayPort is < 1024 or > 65535)
            s.AirPlayPort = 7000;
        if (s.QuickSharePort is < 1024 or > 65535)
            s.QuickSharePort = 49495;
        if (s.ChromecastPort is < 1024 or > 65535)
            s.ChromecastPort = 8009;
        if (s.AirDropMode is not ("ondemand" or "off"))
            s.AirDropMode = "ondemand";
        if (s.ActiveNearbyService is not ("airdrop" or "quickshare"))
            s.ActiveNearbyService = "airdrop";
        if (s.AirDropEnabled && s.QuickShareEnabled)
        {
            if (string.Equals(s.ActiveNearbyService, "quickshare", StringComparison.OrdinalIgnoreCase))
                s.AirDropEnabled = false;
            else
                s.QuickShareEnabled = false;
        }
        if (s.AirPlayEnabled && s.ChromecastEnabled)
            s.ChromecastEnabled = false;
        if (s.ChromecastEnabled && s.AirDropEnabled)
            s.AirDropEnabled = false;
        if (s.AirPlayEnabled && s.QuickShareEnabled)
            s.QuickShareEnabled = false;
        if (s.ThemeMode is not ("System" or "Dark" or "Light"))
            s.ThemeMode = "Dark";
        if (s.IslandTheme is not ("Obsidian" or "Midnight" or "Aurora" or "Ocean" or "Sunset" or "FrostLight"))
            s.IslandTheme = "Obsidian";
        if (s.ClipboardPort is < 1024 or > 65535)
            s.ClipboardPort = 47890;
        if (string.IsNullOrWhiteSpace(s.ClipboardToken) || s.ClipboardToken.Trim().Length < 4)
            s.ClipboardToken = GetDefaultDeterministicToken();
        else
            s.ClipboardToken = s.ClipboardToken.Trim();
        s.ClipboardMdnsHost = string.IsNullOrWhiteSpace(s.ClipboardMdnsHost)
            ? BuildDefaultMdnsLabel(s.DeviceName)
            : SanitizeMdnsLabel(s.ClipboardMdnsHost);
        s.ClipboardPin = NormalizePin(s.ClipboardPin);
        if (s.ClipboardPinEnabled && string.IsNullOrEmpty(s.ClipboardPin))
            s.ClipboardPin = GenerateRandomPin();
        s.SendToPcShortcutUrl = NormalizeOptionalHttpUrl(s.SendToPcShortcutUrl);
        s.CopyFromPcShortcutUrl = NormalizeOptionalHttpUrl(s.CopyFromPcShortcutUrl);
        s.LastBluetoothName = (s.LastBluetoothName ?? "").Trim();
        s.LastBluetoothId = (s.LastBluetoothId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(s.LastBluetoothKind))
            s.LastBluetoothKind = "Phone";
        s.EnabledPluginIds = (s.EnabledPluginIds ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        s.PluginConfigs ??= new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
    }

    public static string NormalizePin(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var clean = new string(raw.Trim().Where(ch => !char.IsControl(ch) && !char.IsWhiteSpace(ch)).ToArray());
        if (clean.Length < 4) return "";
        return clean.Length > 16 ? clean[..16] : clean;
    }

    public static string GenerateRandomPin(int digits = 6)
    {
        int len = Math.Clamp(digits, 4, 8);
        Span<char> chars = stackalloc char[len];
        for (int i = 0; i < len; i++)
            chars[i] = (char)('0' + RandomNumberGenerator.GetInt32(0, 10));
        return new string(chars);
    }

    const string StartupRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string StartupRunValueName = "AiroNotch";

    public static string BuildStartupRunCommand(string exePath) => $"\"{exePath.Trim()}\"";

    public static bool ApplyWindowsStartup(bool enabled, string? exePath = null, string? subKey = null)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(subKey ?? StartupRunSubKey);
            if (key is null) return false;
            if (enabled)
            {
                var path = string.IsNullOrWhiteSpace(exePath) ? Environment.ProcessPath : exePath;
                if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    return false;
                key.SetValue(StartupRunValueName, BuildStartupRunCommand(path), Microsoft.Win32.RegistryValueKind.String);
                key.DeleteValue("AiroSharePlay", throwOnMissingValue: false);
            }
            else
            {
                key.DeleteValue(StartupRunValueName, throwOnMissingValue: false);
                key.DeleteValue("AiroSharePlay", throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsWindowsStartupEnabled(string? subKey = null)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey ?? StartupRunSubKey, writable: false);
            return key?.GetValue(StartupRunValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static string SanitizeMdnsLabel(string? raw)
    {
        var sb = new System.Text.StringBuilder();
        bool prevDash = false;
        foreach (char ch in (raw ?? "").Trim().ToLowerInvariant())
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(ch);
                prevDash = false;
            }
            else if ((ch is ' ' or '-' or '_') && sb.Length > 0 && !prevDash)
            {
                sb.Append('-');
                prevDash = true;
            }
            if (sb.Length >= 48) break;
        }
        var res = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(res) ? "airoshareplay" : res;
    }

    public static string BuildDefaultMdnsLabel(string? deviceName)
    {
        var baseLabel = SanitizeMdnsLabel(deviceName);
        if (baseLabel.Length > 42) baseLabel = baseLabel[..42].TrimEnd('-');
        return baseLabel.EndsWith("-airo", StringComparison.Ordinal) ? baseLabel : $"{baseLabel}-airo";
    }

    public static string GetDefaultDeterministicToken()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string guid && !string.IsNullOrWhiteSpace(guid))
            {
                var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("AiroSharePlayClip:" + guid.Trim()));
                return Convert.ToHexString(hash)[..16].ToLowerInvariant();
            }
        }
        catch { }
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("AiroSharePlayClip:" + Environment.MachineName)))[..16].ToLowerInvariant();
    }

    public static string NormalizeOptionalHttpUrl(string? raw)
    {
        var t = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(t)) return "";
        return Uri.TryCreate(t, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : "";
    }

    public static void Save(AppSettings s, string? path = null)
    {
        Normalize(s);
        var file = path ?? DefaultPath;
        var dir = Path.GetDirectoryName(file)!;
        var json = JsonSerializer.Serialize(s, JsonOpts);
        lock (SaveLock)
        {
            Directory.CreateDirectory(dir);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, file, overwrite: true);
        }
    }
}
