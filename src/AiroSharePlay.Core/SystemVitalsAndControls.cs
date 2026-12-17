using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AiroSharePlay.Core;

public sealed record ActiveMediaSnapshot(
    bool IsPlaying,
    string Title,
    string AppName,
    uint ProcessId)
{
    public static readonly ActiveMediaSnapshot None = new(false, "", "", 0);
}

/// <summary>
/// Zero-dependency Windows Core Audio detector (IMMDeviceEnumerator + IAudioSessionManager2 + IAudioMeterInformation)
/// that detects active audio playback from media players and browsers for the relaxed Dynamic Island bar.
/// </summary>
public sealed class ActiveMediaDetector
{
    static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "audiodg", "svchost", "explorer", "SearchHost", "ShellExperienceHost",
        "StartMenuExperienceHost", "LockApp", "RuntimeBroker", "SystemSettings",
        "TextInputHost", "Idle", "System"
    };

    static readonly Dictionary<string, string> FriendlyApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["spotify"] = "Spotify",
        ["vlc"] = "VLC",
        ["chrome"] = "Chrome",
        ["msedge"] = "Edge",
        ["firefox"] = "Firefox",
        ["brave"] = "Brave",
        ["opera"] = "Opera",
        ["applemusic"] = "Apple Music",
        ["itunes"] = "iTunes",
        ["microsoft.media.player"] = "Media Player",
        ["music.ui"] = "Media Player",
        ["foobar2000"] = "foobar2000",
        ["mpv"] = "mpv",
        ["mpc-hc64"] = "MPC-HC",
        ["mpc-hc"] = "MPC-HC",
        ["potplayermini64"] = "PotPlayer",
        ["tidal"] = "TIDAL",
        ["deezer"] = "Deezer",
    };

    static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "firefox", "opera", "vivaldi", "arc", "thorium", "zen"
    };

    static readonly string[] SuffixesToStrip =
    [
        " - Google Chrome",
        " - Microsoft\u200B Edge",
        " - Microsoft Edge",
        " - Mozilla Firefox",
        " - Brave",
        " - Opera",
        " - VLC media player",
        " - YouTube",
        " - Spotify",
    ];

    ActiveMediaSnapshot _lastActive = ActiveMediaSnapshot.None;
    DateTime _lastAudibleUtc = DateTime.MinValue;
    DateTime _suppressUntilUtc = DateTime.MinValue;

    public void NotifyPauseToggled()
    {
        _lastAudibleUtc = DateTime.MinValue;
        _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(700);
    }

    public ActiveMediaSnapshot Sample()
    {
        if (DateTime.UtcNow < _suppressUntilUtc)
            return ActiveMediaSnapshot.None;

        var now = DateTime.UtcNow;
        IReadOnlyList<SmtcMediaSession> smtcSessions = WindowsSmtcReader.ReadSessions();
        ActiveMediaSnapshot? bestAudible = null;
        int bestScore = -1;
        bool lastPidStillActiveSession = false;

        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            ForEachActiveAudioSession(enumerator, dataFlow: 0 /*eRender*/, role: 1 /*eMultimedia*/, (ctrl, ctrl2, pid) =>
            {
                if (pid == _lastActive.ProcessId)
                    lastPidStillActiveSession = true;

                float peak = 0;
                if (ctrl is IAudioMeterInformation meter)
                    meter.GetPeakValue(out peak);

                if (peak <= 0.0008f) return;

                string procName = "";
                string windowTitle = "";
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    procName = proc.ProcessName ?? "";
                    if (IgnoredProcesses.Contains(procName)) return;
                    windowTitle = proc.MainWindowTitle ?? "";
                    if (string.IsNullOrWhiteSpace(windowTitle))
                        windowTitle = FindSiblingWindowTitle(procName);
                }
                catch
                {
                    return;
                }

                string app = FriendlyApps.TryGetValue(procName, out var friendly) ? friendly : procName;
                if (string.IsNullOrWhiteSpace(app)) app = "Media";

                string? displayName = ctrl.GetDisplayName(out var dn) == 0 &&
                                      !string.IsNullOrWhiteSpace(dn) && !dn.StartsWith("@%", StringComparison.Ordinal)
                    ? dn
                    : null;
                string cleanedTitle = ResolveMediaTitle(smtcSessions, procName, app, windowTitle, displayName);

                int score = FriendlyApps.ContainsKey(procName) ? 2 : 1;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestAudible = new ActiveMediaSnapshot(true, cleanedTitle, app, pid);
                }
            });
        }
        catch
        {
            return ActiveMediaSnapshot.None;
        }

        if (bestAudible is not null)
        {
            _lastActive = bestAudible;
            _lastAudibleUtc = now;
            return bestAudible;
        }

        if (_lastActive.IsPlaying && lastPidStillActiveSession && (now - _lastAudibleUtc).TotalSeconds <= 2.4)
            return _lastActive;

        _lastActive = ActiveMediaSnapshot.None;
        return ActiveMediaSnapshot.None;
    }

    public static string ResolveMediaTitle(
        IReadOnlyList<SmtcMediaSession> smtcSessions,
        string procName,
        string friendlyApp,
        string? windowTitle,
        string? audioDisplayName = null)
    {
        var smtcMatch =
            smtcSessions.FirstOrDefault(s => s.IsPlaying && !string.IsNullOrWhiteSpace(s.Title) && MatchesSmtcSource(s.SourceAppId, procName, friendlyApp))
            ?? smtcSessions.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Title) && MatchesSmtcSource(s.SourceAppId, procName, friendlyApp))
            ?? smtcSessions.FirstOrDefault(s => s.IsPlaying && !string.IsNullOrWhiteSpace(s.Title));

        if (smtcMatch is not null)
        {
            string title = CleanWindowTitle(smtcMatch.Title, friendlyApp);
            string artist = smtcMatch.Artist.Trim();
            if (!string.IsNullOrWhiteSpace(artist) &&
                !title.Contains(artist, StringComparison.OrdinalIgnoreCase))
            {
                return $"{title} — {artist}";
            }
            return title;
        }

        // Browsers keep changing MainWindowTitle to whichever unrelated webpage tab is active;
        // never display an unrelated active tab name (like "SVG Viewer") as a playing track.
        if (BrowserProcesses.Contains(procName))
            return $"{friendlyApp} Audio";

        string cleaned = CleanWindowTitle(windowTitle, friendlyApp);
        if (string.IsNullOrWhiteSpace(cleaned) && !string.IsNullOrWhiteSpace(audioDisplayName))
            cleaned = CleanWindowTitle(audioDisplayName, friendlyApp);
        return string.IsNullOrWhiteSpace(cleaned) ? friendlyApp : cleaned;
    }

    static bool MatchesSmtcSource(string sourceAppId, string procName, string friendlyApp)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
        if (sourceAppId.Contains(procName, StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains(friendlyApp, StringComparison.OrdinalIgnoreCase))
            return true;
        if (procName.Equals("msedge", StringComparison.OrdinalIgnoreCase) &&
            sourceAppId.Contains("Edge", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    public static string CleanWindowTitle(string? rawTitle, string fallbackApp)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
            return "";
        string t = rawTitle.Trim();
        foreach (var suffix in SuffixesToStrip)
        {
            if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                t = t[..^suffix.Length].Trim();
                break;
            }
        }
        if (t.StartsWith("YouTube", StringComparison.OrdinalIgnoreCase) && t.Length <= 10)
            t = "YouTube";
        return string.IsNullOrWhiteSpace(t) ? fallbackApp : t;
    }

    static string FindSiblingWindowTitle(string processName)
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(p.MainWindowTitle))
                        return p.MainWindowTitle;
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch { }
        return "";
    }

    internal static IEnumerable<string> SampleActiveCaptureApps()
    {
        var list = new List<string>();
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            ForEachActiveAudioSession(enumerator, dataFlow: 1 /*eCapture*/, role: 0 /*eConsole*/, (_, _, pid) =>
            {
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    var name = proc.ProcessName ?? "";
                    if (!IgnoredProcesses.Contains(name))
                        list.Add(FriendlyApps.TryGetValue(name, out var f) ? f : name);
                }
                catch { }
            });
        }
        catch { }
        return list;
    }

    static void ForEachActiveAudioSession(
        IMMDeviceEnumerator enumerator,
        int dataFlow,
        int role,
        Action<IAudioSessionControl, IAudioSessionControl2, uint> visitor)
    {
        int selfPid = Environment.ProcessId;
        int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, role, out var device);
        if (hr != 0 || device is null) return;
        try
        {
            var iidMgr = typeof(IAudioSessionManager2).GUID;
            hr = device.Activate(ref iidMgr, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out var mgrObj);
            if (hr != 0 || mgrObj is not IAudioSessionManager2 mgr) return;
            try
            {
                if (mgr.GetSessionEnumerator(out var sessions) != 0 || sessions is null) return;
                try
                {
                    sessions.GetCount(out int count);
                    for (int i = 0; i < count; i++)
                    {
                        if (sessions.GetSession(i, out var ctrl) != 0 || ctrl is null) continue;
                        try
                        {
                            if (ctrl.GetState(out int state) != 0 || state != 1) continue;
                            if (ctrl is not IAudioSessionControl2 ctrl2) continue;
                            if (ctrl2.IsSystemSoundsSession() == 0) continue;
                            if (ctrl2.GetProcessId(out uint pid) != 0 || pid == 0 || pid == (uint)selfPid) continue;
                            visitor(ctrl, ctrl2, pid);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(ctrl);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(sessions);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(mgr);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(device);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, int StreamFlags, out IntPtr SessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, int StreamFlags, out IntPtr AudioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float pfPeak);
    }
}

public sealed record SystemVitalsSnapshot(
    int CpuPercent,
    int RamPercent,
    int BatteryPercent,
    bool OnAcPower,
    bool HasBattery,
    string NetDownLabel,
    string NetUpLabel);

/// <summary>
/// Zero-dependency Windows system vitals sampler (CPU, RAM, Battery, Network throughput)
/// and universal media/volume hardware key dispatcher for Dynamic Island quick controls.
/// </summary>
public sealed class SystemVitalsMonitor
{
    ulong _prevIdle;
    ulong _prevKernel;
    ulong _prevUser;
    long _prevBytesRx;
    long _prevBytesTx;
    DateTime _prevSampleUtc;
    bool _primed;

    public SystemVitalsSnapshot Sample()
    {
        var now = DateTime.UtcNow;
        int cpuPct = 0;
        if (GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            ulong idle = ToUInt64(idleFt);
            ulong kernel = ToUInt64(kernelFt);
            ulong user = ToUInt64(userFt);
            if (_primed)
            {
                ulong dIdle = idle - _prevIdle;
                ulong dTotal = (kernel - _prevKernel) + (user - _prevUser);
                if (dTotal > 0)
                    cpuPct = Math.Clamp((int)Math.Round(100.0 * (dTotal - dIdle) / dTotal), 0, 100);
            }
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
        }

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);
        int ramPct = (int)Math.Clamp(mem.dwMemoryLoad, 0, 100);

        bool hasBat = false, ac = true;
        int batPct = 100;
        if (GetSystemPowerStatus(out var pwr))
        {
            ac = pwr.ACLineStatus == 1;
            if ((pwr.BatteryFlag & 128) == 0 && pwr.BatteryLifePercent <= 100)
            {
                hasBat = true;
                batPct = pwr.BatteryLifePercent;
            }
        }

        long rx = 0, tx = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var st = ni.GetIPv4Statistics();
                rx += st.BytesReceived;
                tx += st.BytesSent;
            }
        }
        catch { }

        double rxPerSec = 0, txPerSec = 0;
        if (_primed)
        {
            double secs = Math.Max(0.25, (now - _prevSampleUtc).TotalSeconds);
            rxPerSec = Math.Max(0, rx - _prevBytesRx) / secs;
            txPerSec = Math.Max(0, tx - _prevBytesTx) / secs;
        }
        _prevBytesRx = rx;
        _prevBytesTx = tx;
        _prevSampleUtc = now;
        _primed = true;

        return new SystemVitalsSnapshot(
            cpuPct,
            ramPct,
            batPct,
            ac,
            hasBat,
            FormatRate(rxPerSec),
            FormatRate(txPerSec));
    }

    public static string FormatRate(double bytesPerSec) => bytesPerSec switch
    {
        >= 1_048_576 => $"{bytesPerSec / 1_048_576.0:0.0} MB/s",
        >= 1024 => $"{bytesPerSec / 1024.0:0} KB/s",
        _ => "0 KB/s",
    };

    static ulong ToUInt64(FILETIME ft) => ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    public static void SendMediaPlayPause() => TapVk(0xB3);
    public static void SendMediaNext() => TapVk(0xB0);
    public static void SendMediaPrev() => TapVk(0xB1);
    public static void SendVolumeMute() => TapVk(0xAD);
    public static void SendVolumeDown() => TapVk(0xAE);
    public static void SendVolumeUp() => TapVk(0xAF);

    static void TapVk(byte vk)
    {
        try
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 2, UIntPtr.Zero);
        }
        catch { }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("user32.dll")]
    static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [StructLayout(LayoutKind.Sequential)]
    struct FILETIME { public int dwLowDateTime; public int dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }
}

public sealed record PrivacyUsageSnapshot(
    IReadOnlyList<string> MicApps,
    IReadOnlyList<string> CameraApps,
    IReadOnlyList<string> LocationApps)
{
    public static readonly PrivacyUsageSnapshot Empty = new([], [], []);
    public bool MicActive => MicApps.Count > 0;
    public bool CameraActive => CameraApps.Count > 0;
    public bool LocationActive => LocationApps.Count > 0;
    public bool AnyActive => MicActive || CameraActive || LocationActive;

    public string FormatTooltip()
    {
        var parts = new List<string>(3);
        if (CameraActive) parts.Add($"Camera: {string.Join(", ", CameraApps)}");
        if (MicActive) parts.Add($"Mic: {string.Join(", ", MicApps)}");
        if (LocationActive) parts.Add($"Location: {string.Join(", ", LocationApps)}");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Privacy sensors idle";
    }
}

/// <summary>
/// Reads Windows CapabilityAccessManager ConsentStore to report live Microphone, Camera, and Location access.
/// </summary>
public static class PrivacySensorMonitor
{
    public static PrivacyUsageSnapshot Read() =>
        new(ReadCapability("microphone"), ReadCapability("webcam"), ReadCapability("location"));

    static List<string> ReadCapability(string capability)
    {
        var apps = new List<string>();
        ReadHive(Registry.CurrentUser, capability, apps);
        ReadHive(Registry.LocalMachine, capability, apps);
        if (capability == "microphone")
            apps.AddRange(ActiveMediaDetector.SampleActiveCaptureApps());
        return apps
            .Where(a => !string.IsNullOrWhiteSpace(a) &&
                        !a.Equals("AiroNotch", StringComparison.OrdinalIgnoreCase) &&
                        !a.Equals("AiroSharePlay", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    static void ReadHive(RegistryKey hive, string capability, List<string> apps)
    {
        try
        {
            using var root = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{capability}");
            if (root is null) return;

            foreach (var sub in root.GetSubKeyNames())
            {
                if (sub.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    using var np = root.OpenSubKey(sub);
                    if (np is null) continue;
                    foreach (var exe in np.GetSubKeyNames())
                    {
                        using var k = np.OpenSubKey(exe);
                        if (!IsEntryActive(k)) continue;
                        var path = exe.Replace('#', '\\');
                        var name = Path.GetFileNameWithoutExtension(path);
                        if (IsExeRunning(path, name))
                            apps.Add(name);
                    }
                }
                else
                {
                    using var k = root.OpenSubKey(sub);
                    if (IsEntryActive(k))
                        apps.Add(FormatPackagedName(sub));
                }
            }
        }
        catch { }
    }

    static bool IsEntryActive(RegistryKey? k)
    {
        if (k is null) return false;
        long start = TryReadLong(k.GetValue("LastUsedTimeStart"));
        long stop = TryReadLong(k.GetValue("LastUsedTimeStop"));
        if (start <= 0 || stop != 0) return false;
        try
        {
            return DateTime.UtcNow - DateTime.FromFileTimeUtc(start) < TimeSpan.FromHours(12);
        }
        catch
        {
            return false;
        }
    }

    static long TryReadLong(object? v) => v switch
    {
        long l => l,
        int i => i,
        _ => 0,
    };

    static bool IsExeRunning(string path, string exeName)
    {
        var procs = Process.GetProcessesByName(exeName);
        try
        {
            foreach (var p in procs)
            {
                try
                {
                    if (string.Equals(p.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            foreach (var p in procs) p.Dispose();
        }
    }

    public static string FormatPackagedName(string familyName)
    {
        var baseId = familyName.Split('_')[0];
        int dot = baseId.LastIndexOf('.');
        return dot >= 0 && dot + 1 < baseId.Length ? baseId[(dot + 1)..] : baseId;
    }
}
