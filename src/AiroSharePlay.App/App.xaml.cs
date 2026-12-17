using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using AiroSharePlay.Core;
using AiroSharePlay.Core.Plugins;
using AiroSharePlay.DynamicIsland;
using Forms = System.Windows.Forms;

namespace AiroSharePlay.App;

public partial class App : Application
{
    Mutex? _singleInstance;
    EventWaitHandle? _showSignal;
    Forms.NotifyIcon? _tray;
    ResourceDictionary? _themeDict;
    ResourceDictionary? _stylesDict;
    AirPlayWindow? _airPlayWindow;
    DynamicIslandWindow? _dynamicIsland;
    Forms.ToolStripMenuItem? _islandTrayItem;
    string[]? _stagedDropFiles;
    bool _islandSendActive;
    string _islandSendTitle = "";
    string _islandSendDetail = "";
    double _islandSendProgress;
    bool _islandSendWaiting;
    DispatcherTimer? _watchdogTimer;
    DispatcherTimer? _sweepTimer;
    DispatcherTimer? _netDebounceTimer;
    bool _pendingForceMdns;
    ClipWatch? _clipWatch;
    uint _suppressClipSeq;
    DateTime _suppressClipUntilUtc = DateTime.MinValue;
    string _lastBalloonTab = "nearby";

    int _awdlIndex = -1;
    string _lastRadio = "";
    bool _restartingAirDrop;
    bool _restartingQuickShare;
    bool _isExiting;
    bool _isRepairingService;
    bool _wakeAirDropOnReady;
    bool _isUiSelfTest;
    TaskCompletionSource<bool>? _radioOffWaiter;
    NetworkRouteInfo? _lastObservedRoute;
    bool _hadWifiBeforeAirDrop;
    bool _wifiPausedForAirDrop;
    readonly InternetConnectivityMonitor _internetMonitor = new();
    DateTime _networkWatchArmedAtUtc = DateTime.UtcNow.AddSeconds(4);
    DateTime _lastNetworkDialogUtc = DateTime.MinValue;
    NetworkSwitchDialog? _networkSwitchDialog;
    DateTime _lastOutgoingClipNoticeUtc = DateTime.MinValue;
    AirPlayWindow? _castWindow;
    readonly ActiveMediaDetector _mediaDetector = new();
    ActiveMediaSnapshot _latestMedia = ActiveMediaSnapshot.None;
    DispatcherTimer? _mediaTimer;
    bool _pollingMedia;
    SystemCapabilityReport? _capabilityReport;
    bool _showCapabilityBanner;
    string _mirrorSwitchWarning = "";
    string _nearbySwitchWarning = "";
    DispatcherTimer? _switchWarningTimer;
    bool IsServiceWifiManaged => WifiCoordinator.IsServiceWifiManaged;
    sealed record SendJob(string TxId, string PeerId, string PeerName, string[] Files, string Protocol = "airdrop");
    readonly Dictionary<string, SendJob> _sendJobs = new(StringComparer.Ordinal);

    public AppSettings Settings { get; private set; } = new();
    public ServiceBridge Service { get; } = new();
    public WifiCredentialStore WifiVault { get; } = new();
    public WifiSharingCoordinator WifiCoordinator { get; }

    public App()
    {
        WifiCoordinator = new WifiSharingCoordinator(WifiVault, Service);
    }
    public AirDropEngine AirDrop { get; } = new();
    public QuickShareEngine QuickShare { get; } = new();
    public AirPlayEngine AirPlay { get; } = new();
    public ChromecastEngine Chromecast { get; } = new();
    public PluginHost Plugins { get; } = new();
    public BluetoothCallService BluetoothCalls { get; } = new();
    public BluetoothHubService BluetoothHub { get; } = new();
    public BluetoothPairingService BluetoothPairing { get; } = new();
    public BluetoothContactsStore BluetoothContacts { get; } = new();
    public BluetoothMessagesStore BluetoothMessages { get; } = new();
    public BluetoothPhoneMediaService BluetoothMedia { get; } = new();
    public AppleAncsService AppleAncs { get; } = new();
    string _mediaSourcePref = "auto";
    readonly List<IslandBluetoothNotificationItem> _btNotifications = [];
    readonly HashSet<ulong> _autoSyncedPhones = [];
    bool _btControlForScan;
    bool _btControlForPairing;
    bool _btExclusiveActive;
    bool _startupConnectionAnnounced;
    bool _startupAutoConnectAttempted;
    bool _startupBatteryReleased;
    bool _btAutoConnecting;
    string _lastIncomingCallerName = "";
    string _lastIncomingCallerPhone = "";
    int _contactsSyncDepth;
    int _recentsSyncDepth;
    int _messagesSyncDepth;
    int _initialSyncRunning;
    readonly object _reconnectGate = new();
    CancellationTokenSource? _btReconnectCts;
    readonly HashSet<uint> _unackedMissedUids = [];
    readonly HashSet<uint> _ackedMissedUids = [];
    readonly HashSet<string> _seenMissedKeys = new(StringComparer.Ordinal);
    readonly BluetoothConnectionStabilityGate _btStability = new();
    DateTime _suppressSysBtOffNoticeUntilUtc;
    bool _isTogglingBtRadio;
    bool _isHealingBluetooth;
    bool _startupBtHandledByFlow;
    string? _btConnectingProfileKey;
    string? _btConnectingDeviceName;
    string? _btFailedProfileKey;
    string? _btFailedReason;
    DateTime _btFailedClearAtUtc;
    bool _missedBaselinePrimed;
    int _unackedMissedExtra;
    string _repairStatusText = "";
    public ClipboardHistoryStore ClipboardHistory { get; private set; } = new();
    public ClipboardServer ClipboardServer { get; } = new();
    public MdnsResponder ClipboardMdns { get; } = new();

    public ObservableCollection<PeerDevice> Peers { get; } = [];
    public ObservableCollection<TransferOffer> Offers { get; } = [];
    public ObservableCollection<ClipboardItem> ClipboardItems { get; } = [];

    public WifiCompatibilityReport WifiCompatibility { get; private set; } =
        new(WifiSupportLevel.NoneDetected, false, "", "", []);
    public bool IsAirDropHardwareSupported => WifiCompatibility.CanUseAirDrop;
    public bool IsQuickShareMode => string.Equals(Settings.ActiveNearbyService, "quickshare", StringComparison.OrdinalIgnoreCase);
    public bool ServiceConnected { get; private set; }
    public bool RadioOn { get; private set; }
    public string RadioState { get; private set; } = "";
    public string RadioDetail { get; private set; } = "";
    public int Channel { get; private set; }
    public bool BeaconUnavailable { get; private set; }
    public int ContactsOnlyCount { get; private set; }
    public bool ServiceNeedsRepair => CheckServiceNeedsRepair();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
            AppLogger.Write("fatal", ev.ExceptionObject?.ToString() ?? "Unknown AppDomain exception");
        DispatcherUnhandledException += (_, ev) =>
        {
            AppLogger.Write("fatal-ui", ev.Exception.ToString());
            ev.Handled = false;
        };

        if (e.Args.Contains("--check-wifi-json", StringComparer.Ordinal))
        {
            var compat = Core.WifiCompatibility.ScanSystem();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                canUseAirDrop = compat.CanUseAirDrop,
                level = compat.OverallLevel.ToString(),
                headline = compat.Headline,
                detail = compat.Detail,
                cards = compat.Cards.Select(c => new
                {
                    c.ShortId,
                    c.HardwareId,
                    c.AdapterName,
                    c.ChipName,
                    c.Vendor,
                    level = c.Level.ToString(),
                    c.SupportedModes,
                    c.StatusText,
                    c.DetailNote,
                }),
            }));
            Console.Out.Flush();
            Environment.ExitCode = 0;
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--ui-selftest", StringComparer.Ordinal))
        {
            Environment.ExitCode = RunUiSelfTest();
            Shutdown(Environment.ExitCode);
            return;
        }

        _singleInstance = new Mutex(true, @"Local\aironotch-ui", out bool isFirst);
        AppLogger.Write("ui", $"OnStartup pid={Environment.ProcessId} isFirst={isFirst}");
        if (!isFirst)
        {
            try
            {
                using var sig = EventWaitHandle.OpenExisting(@"Local\aironotch-show");
                sig.Set();
                AppLogger.Write("ui", "Signaled existing instance to show window");
            }
            catch (Exception ex)
            {
                AppLogger.Write("ui", $"Signal existing instance failed: {ex.Message}");
            }
            Shutdown();
            return;
        }

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\aironotch-show");
        var showThread = new Thread(() =>
        {
            while (!_isExiting && _showSignal is { } ev)
            {
                try
                {
                    if (!ev.WaitOne()) continue;
                    if (_isExiting || _showSignal is null) break;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!Settings.DynamicIslandEnabled)
                        {
                            Settings.DynamicIslandEnabled = true;
                            SettingsStore.Save(Settings);
                            ApplyDynamicIslandSettings();
                        }
                        _dynamicIsland?.ExpandHub();
                    });
                }
                catch { break; }
            }
        }) { IsBackground = true, Name = "AiroNotch.ShowSignal" };
        showThread.Start();

        Settings = SettingsStore.Load();
        if (Settings.StartOnWindowsStartup)
            SettingsStore.ApplyWindowsStartup(true);
        ApplyTheme();
        WifiCompatibility = Core.WifiCompatibility.ScanSystem();
        _capabilityReport = CapabilityDiagnostics.Evaluate(WifiCompatibility);
        AppLogger.Write("compat", $"canUseAirDrop={WifiCompatibility.CanUseAirDrop} level={WifiCompatibility.OverallLevel} headline={WifiCompatibility.Headline}");
        bool startupSettingsChanged = false;
        bool isFreshInstall = !Settings.HasChosenDefaultService || !Settings.HasRunInitialHardwareCheck;
        if (!Settings.HasChosenDefaultService)
        {
            Settings.HasChosenDefaultService = true;
            if (WifiCompatibility.CanUseAirDrop)
            {
                Settings.ActiveNearbyService = "airdrop";
                Settings.AirDropEnabled = false;
                Settings.QuickShareEnabled = false;
            }
            else
            {
                Settings.ActiveNearbyService = "quickshare";
                Settings.QuickShareEnabled = true;
                Settings.AirDropEnabled = false;
            }
            startupSettingsChanged = true;
        }
        if (Settings.AirDropEnabled && Settings.QuickShareEnabled)
        {
            if (IsQuickShareMode) Settings.AirDropEnabled = false;
            else Settings.QuickShareEnabled = false;
            startupSettingsChanged = true;
        }
        if (!Settings.HasRunInitialHardwareCheck)
        {
            Settings.HasRunInitialHardwareCheck = true;
            startupSettingsChanged = true;
            _showCapabilityBanner = true;
        }
        if (startupSettingsChanged)
            SettingsStore.Save(Settings);

        WireWifiCoordinator();
        WireService();
        WireAirDrop();
        WireQuickShare();
        WireAirPlay();
        WireChromecast();
        WireClipboard();
        WirePlugins();
        InitTray();

        Service.Start();
        _internetMonitor.StatusChanged += _ => Dispatcher.BeginInvoke(SyncDynamicIsland);
        _internetMonitor.Start();
        ApplySettings(syncRadioMode: false);

        _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _watchdogTimer.Tick += async (_, _) => await RunWatchdogAsync();
        _watchdogTimer.Start();

        _netDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _netDebounceTimer.Tick += async (_, _) =>
        {
            _netDebounceTimer?.Stop();
            bool forceMdns = _pendingForceMdns;
            _pendingForceMdns = false;
            await ReconcileLanServicesAsync(forceMdnsRejoin: forceMdns);
        };
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

        _mediaTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _mediaTimer.Tick += async (_, _) => await RefreshActiveMediaAsync();
        _mediaTimer.Start();
        _ = RefreshActiveMediaAsync();

        _sweepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _sweepTimer.Tick += (_, _) =>
        {
            int before = Peers.Count;
            PeerRosterLogic.SweepStale(Peers, TimeSpan.FromMilliseconds(450));
            if (Peers.Count != before) SyncDynamicIsland();
        };
        _sweepTimer.Start();

        SessionEnding += (_, _) =>
        {
            if (!_isExiting) QuitCleanly();
        };

        WifiCoordinator.StartRadioMonitor();
        _ = WifiCoordinator.RefreshWindowsWifiAsync();
        if (!Settings.DynamicIslandEnabled)
        {
            Settings.DynamicIslandEnabled = true;
            SettingsStore.Save(Settings);
            ApplyDynamicIslandSettings();
        }
        AppLogger.Write("ui", "Started in Dynamic Island mode");
        if (Settings.QuickShareEnabled)
            TriggerNearbyScan();

        if (!MaybeShowStartupServicePopup(isFreshInstall) && _showCapabilityBanner)
            _dynamicIsland?.ExpandHub(IslandHubTab.Drop);
    }

    bool MaybeShowStartupServicePopup(bool isFreshInstall)
    {
        if (!IsAirDropHardwareSupported || RuntimeLocator.FindServiceExe() is null) return false;
        bool needsInstallOrRepair = !IsServiceRegisteredInScm() || ServiceNeedsRepair;
        if (!needsInstallOrRepair && !isFreshInstall) return false;

        Dispatcher.BeginInvoke(() =>
        {
            if (_isExiting) return;
            var setupWin = new ServiceSetupWindow(needsInstallOrRepair);
            setupWin.Closed += (_, _) =>
            {
                if (!_isExiting && _showCapabilityBanner)
                    _dynamicIsland?.ExpandHub(IslandHubTab.Drop);
            };
            setupWin.Show();
        }, DispatcherPriority.Loaded);
        return true;
    }

    public void ApplyTheme()
    {
        bool dark = NativeBackdrop.IsDarkPreferred(Settings.ThemeMode);
        var freshTheme = new ResourceDictionary
        {
            Source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative)
        };
        if (_themeDict is not null) Resources.MergedDictionaries.Remove(_themeDict);
        Resources.MergedDictionaries.Insert(0, freshTheme);
        _themeDict = freshTheme;

        if (_stylesDict is null)
        {
            _stylesDict = new ResourceDictionary { Source = new Uri("Themes/Styles.xaml", UriKind.Relative) };
            Resources.MergedDictionaries.Add(_stylesDict);
        }
        _dynamicIsland?.ApplyTheme(dark);
    }

    void WireWifiCoordinator()
    {
        WifiCoordinator.Log += msg => AppLogger.Write("wifi", msg);
        WifiCoordinator.StateChanged += () => Dispatcher.BeginInvoke(SyncDynamicIsland);
        WifiCoordinator.ConnectError += (ssid, err) => Dispatcher.BeginInvoke(() =>
            _dynamicIsland?.NotifyWifiReply(ssid, err));
        WifiCoordinator.LanNetworkChanged += forceMdns => Dispatcher.BeginInvoke(() =>
        {
            _ = ReconcileLanServicesAsync(forceMdnsRejoin: forceMdns);
        });
    }

    void WireService()
    {
        Service.Connected += ok => Dispatcher.BeginInvoke(async () =>
        {
            ServiceConnected = ok;
            if (!ok)
            {
                RadioOn = false;
                RadioState = "";
                RadioDetail = "";
            }
            WifiCoordinator.UpdateServiceFlags(ServiceConnected, RadioOn, RadioState, Settings.AirDropEnabled, Settings.AirDropMode);
            SyncDynamicIsland();

            if (ok && !_isExiting)
            {
                await WifiCoordinator.SyncCredentialsToServiceAsync();
                if (!_isRepairingService && IsServiceRegisteredInScm() && !ServiceNeedsRepair &&
                    Settings.AirDropEnabled && !Settings.QuickShareEnabled && IsAirDropHardwareSupported)
                {
                    _wakeAirDropOnReady = true;
                    await Service.SetModeAsync("ondemand");
                    Service.SetPanelVisible(Settings.DynamicIslandEnabled);
                    if (!RadioOn && RadioState != "starting")
                        Service.Wake(retry: true);
                }
            }
        });
        Service.State += o => Dispatcher.BeginInvoke(() =>
        {
            var radio = (string?)o["radio"] ?? "";
            var detail = (string?)o["detail"] ?? "";
            if (radio == "error" && (RadioState != "error" || RadioDetail != detail) && !string.IsNullOrWhiteSpace(detail))
                AppLogger.Write("service", $"Radio error: {detail}");
            _lastRadio = radio;
            RadioState = radio;
            RadioDetail = detail;
            RadioOn = radio == "on";
            Channel = (int?)o["channel"] ?? 0;
            if (radio is "off" or "error")
                _radioOffWaiter?.TrySetResult(true);
            WifiCoordinator.UpdateServiceFlags(ServiceConnected, RadioOn, RadioState, Settings.AirDropEnabled, Settings.AirDropMode);
            WifiCoordinator.HandleServiceState(o);
            if (RadioOn || radio == "starting")
                _wakeAirDropOnReady = false;
            else if (_wakeAirDropOnReady && radio == "off" && !_isExiting &&
                     Settings.AirDropEnabled && !Settings.QuickShareEnabled && IsAirDropHardwareSupported &&
                     string.Equals(WifiCoordinator.EffectiveMode, "ondemand", StringComparison.OrdinalIgnoreCase))
            {
                _wakeAirDropOnReady = false;
                Service.Wake(retry: true);
            }
            if (!_isExiting && Settings.AirDropEnabled && !Settings.QuickShareEnabled && RadioOn && IsAirDropHardwareSupported && !AirDrop.Running)
                _ = RestartAirDropAsync();
            SyncDynamicIsland();
        });
        Service.Reply += o => Dispatcher.BeginInvoke(() => WifiCoordinator.HandleServiceReply(o));
        Service.Log += line => AppLogger.Write("svc", line);
    }

    public int LastServiceInstallExitCode { get; private set; }

    public async Task<bool> InstallOrRepairServiceAsync()
    {
        if (_isRepairingService) return false;
        var svcExe = RuntimeLocator.FindServiceExe();
        if (svcExe is null)
        {
            AppLogger.Write("service", "Enable/Repair aborted: AiroNotchService.exe was not found beside the app.");
            return false;
        }
        var appDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        _isRepairingService = true;
        bool wasTopmost = _dynamicIsland?.Topmost ?? true;
        if (_dynamicIsland is not null) _dynamicIsland.Topmost = false;
        SyncDynamicIsland();

        int exitCode = 1;
        try
        {
            exitCode = await Task.Run(() =>
            {
                try
                {
                    using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        svcExe, $"--install-service --app-dir \"{appDir}\"")
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                    });
                    if (p is null) return 1;
                    p.WaitForExit(90000);
                    return p.HasExited ? p.ExitCode : 1;
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    AppLogger.Write("service", "Enable/Repair cancelled by user at UAC prompt.");
                    return 1223;
                }
                catch (Exception ex)
                {
                    AppLogger.Write("service", $"Enable/Repair launch error: {ex.Message}");
                    return 1;
                }
            });

            AppLogger.Write("service", $"Enable/Repair finished with exit code {exitCode}.");
            if (exitCode == 0)
            {
                Service.ReconnectNow();
                var waitDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                while (!ServiceConnected && DateTime.UtcNow < waitDeadline && !_isExiting)
                    await Task.Delay(150);
                Service.RequestStatus();
                if (Settings.AirDropEnabled && !Settings.QuickShareEnabled && IsAirDropHardwareSupported)
                    await ActivateAirDropAsync();
            }
            else
            {
                Service.ReconnectNow();
                Service.RequestStatus();
            }
        }
        finally
        {
            LastServiceInstallExitCode = exitCode;
            _isRepairingService = false;
            if (_dynamicIsland is not null) _dynamicIsland.Topmost = wasTopmost;
            SyncDynamicIsland();
        }
        return exitCode == 0;
    }

    public bool IsServiceRegisteredInScm()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\AiroNotchService");
            return key?.GetValue("ImagePath") is string raw && !string.IsNullOrWhiteSpace(raw);
        }
        catch
        {
            return false;
        }
    }

    static bool CheckServiceNeedsRepair()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\AiroNotchService");
            if (key?.GetValue("ImagePath") is not string raw || string.IsNullOrWhiteSpace(raw))
                return false;
            var path = raw.Trim().Trim('"');
            if (!File.Exists(path) || path.Contains("portable-", StringComparison.OrdinalIgnoreCase))
                return true;

            if (RuntimeLocator.FindServiceExe() is { } bundledExe)
            {
                var installedDll = Path.Combine(Path.GetDirectoryName(path)!, "AiroNotchService.dll");
                var bundledDll = Path.Combine(Path.GetDirectoryName(bundledExe)!, "AiroNotchService.dll");
                if (File.Exists(installedDll) && File.Exists(bundledDll) &&
                    !FilesHaveSameLengthAndHash(installedDll, bundledDll))
                    return true;
            }

            using var rootStore = new System.Security.Cryptography.X509Certificates.X509Store(
                System.Security.Cryptography.X509Certificates.StoreName.Root,
                System.Security.Cryptography.X509Certificates.StoreLocation.LocalMachine);
            rootStore.Open(System.Security.Cryptography.X509Certificates.OpenFlags.ReadOnly);
            bool hasCert = rootStore.Certificates.Any(c =>
                string.Equals(c.Thumbprint, "F8FD86F6543F39FE1036D667C9EE3AD3491F2403", StringComparison.OrdinalIgnoreCase));
            if (!hasCert) return true;
        }
        catch { }
        return false;
    }

    static bool FilesHaveSameLengthAndHash(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (fa.Length != fb.Length) return false;
            using var sa = File.OpenRead(a);
            using var sb = File.OpenRead(b);
            var ha = System.Security.Cryptography.SHA256.HashData(sa);
            var hb = System.Security.Cryptography.SHA256.HashData(sb);
            return ha.AsSpan().SequenceEqual(hb);
        }
        catch { return true; }
    }

    void ClearProtocolPeers(bool isQuickShare)
    {
        foreach (var p in Peers.Where(p => p.IsQuickShare == isQuickShare).ToList())
            Peers.Remove(p);
        SyncDynamicIsland();
    }

    void WireAirDrop()
    {
        AirDrop.Log += line => AppLogger.Write("airdrop", line);
        AirDrop.Event += (proc, o) => Dispatcher.BeginInvoke(() =>
        {
            if (!AirDrop.IsCurrent(proc)) return;
            HandleAirDropEvent(o);
        });
    }

    void WireQuickShare()
    {
        QuickShare.Log += line => AppLogger.Write("quickshare", line);
        QuickShare.Event += (proc, o) => Dispatcher.BeginInvoke(() =>
        {
            if (!QuickShare.IsCurrent(proc)) return;
            HandleQuickShareEvent(o);
        });
    }

    void HandleQuickShareEvent(JsonObject o)
    {
        var ev = (string?)o["event"] ?? "";
        var id = (string?)o["id"] ?? "";
        switch (ev)
        {
            case "ready":
                ClearProtocolPeers(isQuickShare: true);
                if (Settings.DynamicIslandEnabled) QuickShare.Look(true);
                SyncDynamicIsland();
                break;
            case "pin":
            {
                var pin = (string?)o["pin"] ?? "";
                if (string.IsNullOrWhiteSpace(pin) || !_sendJobs.TryGetValue(id, out var job)) break;
                var peer = Peers.FirstOrDefault(p => p.Id == job.PeerId);
                var peerName = peer?.Name ?? job.PeerName;
                if (peer is not null) peer.Status = $"PIN {pin} · Waiting...";
                var summary = AirDropTransferHelper.SummarizeItems(job.Files);
                SetIslandSendState(true, $"PIN {pin} · {peerName}", summary, 0, true);
                break;
            }
            default:
                HandleTransferEvent(o, ev, id, "quickshare");
                break;
        }
    }

    void HandleAirDropEvent(JsonObject o)
    {
        var ev = (string?)o["event"] ?? "";
        var id = (string?)o["id"] ?? "";
        switch (ev)
        {
            case "ready":
                ClearProtocolPeers(isQuickShare: false);
                BeaconUnavailable = false;
                ContactsOnlyCount = 0;
                if (Settings.DynamicIslandEnabled) AirDrop.Look(true);
                SyncDynamicIsland();
                break;
            case "looking":
            {
                bool on = o["on"]?.GetValue<bool>() ?? false;
                bool? beacon = o["beacon"]?.GetValue<bool>();
                BeaconUnavailable = on && beacon == false;
                SyncDynamicIsland();
                break;
            }
            case "unwilling":
                ContactsOnlyCount = Math.Max(0, (int?)o["count"] ?? 0);
                SyncDynamicIsland();
                break;
            default:
                HandleTransferEvent(o, ev, id, "airdrop");
                break;
        }
    }

    void HandleTransferEvent(JsonObject o, string ev, string id, string protocol)
    {
        bool isQs = string.Equals(protocol, "quickshare", StringComparison.OrdinalIgnoreCase);
        switch (ev)
        {
            case "peer":
            {
                bool isNew = Peers.All(p => !string.Equals(p.Id, id, StringComparison.Ordinal));
                var fallbackName = isQs ? "Android Device" : "Apple Device";
                var upserted = PeerRosterLogic.Upsert(Peers, id, (string?)o["name"] ?? fallbackName, (string?)o["model"] ?? "", protocol);
                if (isNew)
                    _dynamicIsland?.ShowDeviceFound(upserted.Name, upserted.Protocol);
                SyncDynamicIsland();
                break;
            }
            case "peer_gone":
                Peers.FirstOrDefault(p => p.Id == id)?.MarkLeaving();
                SyncDynamicIsland();
                break;
            case "asked":
            {
                if (!isQs) Service.Touch();
                var sender = (string?)o["sender"] ?? (isQs ? "Android Device" : "Apple Device");
                var pin = (string?)o["pin"];
                var files = o["files"] as JsonArray;
                int count = files?.Count ?? ((int?)o["links"] ?? 1);
                var firstName = files is { Count: 1 }
                    ? (files[0] is JsonObject fObj
                        ? (string?)fObj["name"]
                        : (files[0] is JsonValue fVal && fVal.TryGetValue<string>(out var fs) ? fs : null))
                    : null;
                var rawSummary = !string.IsNullOrWhiteSpace(firstName) ? firstName : $"{count} item(s)";
                var summary = !string.IsNullOrWhiteSpace(pin) ? $"{rawSummary} · PIN {pin}" : rawSummary;
                bool autoAccept = Settings.AirDropAutoAccept;
                var offer = new TransferOffer
                {
                    Id = id,
                    Sender = sender,
                    Summary = summary,
                    Protocol = protocol,
                    Pin = pin,
                    IsPendingDecision = !autoAccept,
                    Status = autoAccept
                        ? "Receiving..."
                        : (!string.IsNullOrWhiteSpace(pin) ? $"Confirm Quick Share PIN {pin}" : "Wants to send files"),
                };
                Offers.Insert(0, offer);
                if (isQs && autoAccept && (o["waits"]?.GetValue<bool>() ?? true))
                    QuickShare.Answer(id, accept: true);
                NotifyIncomingFile(sender, rawSummary, (long?)o["total"], autoAccept, protocol, pin);
                SyncDynamicIsland();
                break;
            }
            case "incoming":
                if (Offers.FirstOrDefault(x => x.Id == id) is { } inc)
                {
                    inc.IsPendingDecision = false;
                    if (AirDropTransferHelper.ComputeProgressPercent((long?)o["done"], (long?)o["total"], (double?)o["percent"]) is { } pct)
                        inc.Progress = pct;
                    inc.Status = inc.Progress > 0 ? $"Receiving... {inc.Progress:0}%" : "Receiving...";
                    SyncDynamicIsland();
                }
                break;
            case "stored":
                if (!isQs) Service.TransferDone();
                AirDropSoundPlayer.PlayFileReceivedTone();
                if (Offers.FirstOrDefault(x => x.Id == id) is { } done)
                {
                    done.IsPendingDecision = false;
                    done.IsActive = false;
                    done.IsCompleted = true;
                    done.Progress = 100;
                    done.SavedFolder = (string?)o["folder"] ?? Settings.SaveFolder;
                    done.Status = "Saved";
                    SyncDynamicIsland();
                }
                break;
            case "lost":
                if (Offers.FirstOrDefault(x => x.Id == id) is { } lost)
                {
                    Offers.Remove(lost);
                    SyncDynamicIsland();
                }
                break;
            case "send":
            {
                var state = (string?)o["state"] ?? "";
                var reason = (string?)o["reason"] ?? "";
                var detail = (string?)o["detail"] ?? "";
                _sendJobs.TryGetValue(id, out var job);
                var jobProtocol = job?.Protocol ?? protocol;
                var peerId = !string.IsNullOrWhiteSpace((string?)o["peer"]) ? (string)o["peer"]! : (job?.PeerId ?? "");
                var peer = Peers.FirstOrDefault(p => p.Id == peerId);
                var peerName = peer?.Name ?? job?.PeerName ?? "Mobile user";
                var files = job?.Files ?? [];
                var summary = AirDropTransferHelper.SummarizeItems(files);
                var countLabel = files.Length > 1 ? $"{files.Length} files" : summary;

                if (state is "asking" or "sending" or "finishing")
                {
                    var pct = AirDropTransferHelper.ComputeProgressPercent((long?)o["done"], (long?)o["total"], (double?)o["percent"]);
                    if (peer is not null)
                    {
                        peer.Busy = true;
                        peer.Progress = pct ?? 0;
                        peer.Status = state switch
                        {
                            "asking" => "Waiting on device...",
                            "finishing" => "Finishing...",
                            _ => $"Sending {peer.Progress:0}%",
                        };
                    }
                    var bannerTitle = state switch
                    {
                        "asking" => $"Waiting for {peerName} to accept...",
                        "finishing" => $"Finishing transfer to {peerName}...",
                        _ => $"Sending {countLabel} to {peerName} ({(pct ?? 0):0}%)...",
                    };
                    SetIslandSendState(true, bannerTitle, summary, pct ?? 0, (pct ?? 0) < 1.0);
                    break;
                }

                _sendJobs.Remove(id);
                if (state is "done" or "sent")
                {
                    if (peer is not null)
                    {
                        peer.Busy = false;
                        peer.Progress = 0;
                        peer.SetStickyStatus(files.Length > 1 ? $"Sent {files.Length} files!" : "Sent!", TimeSpan.FromSeconds(7));
                    }
                    if (jobProtocol != "quickshare") Service.TransferDone();
                    SetIslandSendState(false, "", "", 0, false);
                    NotifySentCompleted(peerName, files, jobProtocol);
                    break;
                }

                if (peer is not null)
                {
                    peer.Busy = false;
                    peer.Progress = 0;
                    peer.SetStickyStatus(state switch
                    {
                        "declined" or "refused" => "Declined",
                        "cancelled" => "Cancelled",
                        _ => $"Transfer {state}",
                    }, TimeSpan.FromSeconds(5));
                }
                if (jobProtocol != "quickshare") Service.TransferDone();
                SetIslandSendState(false, "", "", 0, false);

                var (canRetry, title, prompt) = AirDropTransferHelper.DescribeSendFailure(state, reason, peerName, detail, jobProtocol);
                if (canRetry)
                {
                    var retryJob = job;
                    Dispatcher.BeginInvoke(() => PromptRetryDeclinedSend(retryJob, title, prompt));
                }
                break;
            }
        }
    }

    void WireAirPlay()
    {
        AirPlay.Log += line => AppLogger.Write("airplay", line);
        AirPlay.ReceiverError += msg => AppLogger.Write("airplay-err", msg);
        AirPlay.Ready += url => Dispatcher.BeginInvoke(() => _airPlayWindow?.LoadUrl(url));
        AirPlay.SessionOpened += (url, name, mirroring) => Dispatcher.BeginInvoke(() =>
        {
            ShowAirPlayWindow(url, name, mirroring);
            SyncDynamicIsland();
        });
        AirPlay.SessionUpdated += (url, name, mirroring) => Dispatcher.BeginInvoke(() =>
        {
            _airPlayWindow?.LoadUrl(url);
            _airPlayWindow?.SetSession(name, mirroring);
            SyncDynamicIsland();
        });
        AirPlay.VideoResized += (w, h) => Dispatcher.BeginInvoke(() => _airPlayWindow?.FitVideoSize(w, h));
        AirPlay.FullscreenRequested += mode => Dispatcher.BeginInvoke(() => _airPlayWindow?.HandleFullscreen(mode));
        AirPlay.SessionEnded += () => Dispatcher.BeginInvoke(() =>
        {
            _airPlayWindow?.CloseOnSessionEnd();
            SyncDynamicIsland();
        });
    }

    void WireChromecast()
    {
        Chromecast.Log += line => AppLogger.Write("chromecast", line);
        Chromecast.ReceiverError += msg => AppLogger.Write("chromecast-err", msg);
        Chromecast.Ready += url => Dispatcher.BeginInvoke(() =>
        {
            _castWindow?.LoadUrl(url);
            SyncDynamicIsland();
        });
        Chromecast.SessionOpened += (url, name, mirroring) => Dispatcher.BeginInvoke(() =>
        {
            ShowCastWindow(url, name, mirroring);
            SyncDynamicIsland();
        });
        Chromecast.SessionUpdated += (url, name, mirroring) => Dispatcher.BeginInvoke(() =>
        {
            _castWindow?.LoadUrl(url);
            _castWindow?.SetSession(string.IsNullOrWhiteSpace(name) ? "Chromecast" : $"Cast · {name}", mirroring);
            SyncDynamicIsland();
        });
        Chromecast.SessionEnded += () => Dispatcher.BeginInvoke(() =>
        {
            _castWindow?.CloseOnSessionEnd();
            SyncDynamicIsland();
        });
    }

    public WifiCompatibilityReport RefreshWifiCompatibility()
    {
        bool wasSupported = IsAirDropHardwareSupported;
        WifiCompatibility = Core.WifiCompatibility.ScanSystem();
        AppLogger.Write("compat", $"Recheck canUseAirDrop={WifiCompatibility.CanUseAirDrop} level={WifiCompatibility.OverallLevel} headline={WifiCompatibility.Headline}");
        ApplySettings(syncRadioMode: !wasSupported && IsAirDropHardwareSupported);
        if (!wasSupported && IsAirDropHardwareSupported) Service.RequestStatus();
        return WifiCompatibility;
    }

    void SetSwitchWarning(string mirrorMsg, string nearbyMsg)
    {
        _mirrorSwitchWarning = mirrorMsg;
        _nearbySwitchWarning = nearbyMsg;
        _switchWarningTimer?.Stop();
        if (!string.IsNullOrWhiteSpace(mirrorMsg) || !string.IsNullOrWhiteSpace(nearbyMsg))
        {
            _switchWarningTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _switchWarningTimer.Tick -= OnSwitchWarningExpired;
            _switchWarningTimer.Tick += OnSwitchWarningExpired;
            _switchWarningTimer.Start();
        }
        SyncDynamicIsland();
    }

    void ClearSwitchWarnings() => SetSwitchWarning("", "");

    void OnSwitchWarningExpired(object? sender, EventArgs e)
    {
        _switchWarningTimer?.Stop();
        _mirrorSwitchWarning = "";
        _nearbySwitchWarning = "";
        SyncDynamicIsland();
    }

    public void SetAirPlayEnabledWithCoupling(bool enabled)
    {
        bool wasCast = Settings.ChromecastEnabled;
        bool wasQuickShare = IsQuickShareMode && Settings.QuickShareEnabled;
        bool wasAirDrop = Settings.AirDropEnabled;
        bool wasQuickShareMode = IsQuickShareMode;
        if (enabled)
        {
            Settings.AirPlayEnabled = true;
            if (wasCast)
            {
                Settings.ChromecastEnabled = false;
                Chromecast.EndSession();
            }
            if (wasAirDrop)
            {
                // AirPlay needs Wi-Fi/LAN connectivity, while legacy AirDrop pauses Wi-Fi.
                Settings.AirDropEnabled = false;
            }
            if (wasQuickShareMode)
            {
                Settings.ActiveNearbyService = "airdrop";
                Settings.QuickShareEnabled = false;
            }
            string msg = (wasCast, wasQuickShare, wasAirDrop) switch
            {
                (true, true, _) => "Android Chromecast & Nearby Share were turned off automatically — Apple AirPlay is now active.",
                (_, _, true) => "Apple AirDrop was turned off automatically — Windows Wi-Fi is resuming for AirPlay.",
                (true, false, false) => "Android Chromecast was turned off automatically — only one screen mirror can run at a time.",
                (false, true, false) => "Android Nearby Share was turned off automatically — Apple AirPlay is now active.",
                _ => "",
            };
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: (wasQuickShareMode || wasAirDrop) && IsAirDropHardwareSupported);
            SetSwitchWarning(msg, (wasQuickShare || wasAirDrop) ? msg : "");
        }
        else
        {
            Settings.AirPlayEnabled = false;
            AirPlay.EndSession();
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: false);
            ClearSwitchWarnings();
        }
    }

    public void SetChromecastEnabledWithCoupling(bool enabled)
    {
        bool wasAirPlay = Settings.AirPlayEnabled;
        bool wasAppleMode = !IsQuickShareMode;
        bool wasAirDrop = wasAppleMode && Settings.AirDropEnabled;
        if (enabled)
        {
            Settings.ChromecastEnabled = true;
            if (wasAirPlay)
            {
                Settings.AirPlayEnabled = false;
                AirPlay.EndSession();
            }
            Settings.ActiveNearbyService = "quickshare";
            Settings.QuickShareEnabled = true;
            Settings.AirDropEnabled = false;
            string msg = (wasAirPlay, wasAirDrop, wasAppleMode) switch
            {
                (true, true, _) => "Apple AirPlay & AirDrop were turned off automatically — Android Chromecast & Nearby Share are now active.",
                (true, false, true) => "Apple AirPlay was turned off automatically — switched to Android Chromecast & Nearby Share.",
                (true, false, false) => "Apple AirPlay was turned off automatically — only one screen mirror can run at a time.",
                (false, true, _) => "Apple AirDrop was turned off automatically — Android Nearby Share & Chromecast are now active.",
                (false, false, true) => "Switched Nearby to Android · Quick Share to run Chromecast.",
                _ => "",
            };
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: wasAppleMode && IsAirDropHardwareSupported);
            SetSwitchWarning(msg, wasAppleMode ? msg : "");
        }
        else
        {
            Settings.ChromecastEnabled = false;
            Chromecast.EndSession();
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: false);
            ClearSwitchWarnings();
        }
    }

    public void SetActiveNearbyService(string protocol)
    {
        // Only switches the viewed Nearby sub-tab (Apple AirDrop vs Android Quick Share).
        // Does NOT auto-enable that service or shut off active Chromecast / AirPlay / opposite engines
        // until the user explicitly turns the toggle ON in that section.
        var normalized = string.Equals(protocol, "quickshare", StringComparison.OrdinalIgnoreCase)
            ? "quickshare"
            : "airdrop";
        if (string.Equals(Settings.ActiveNearbyService, normalized, StringComparison.OrdinalIgnoreCase))
            return;
        Settings.ActiveNearbyService = normalized;
        SettingsStore.Save(Settings);
        ClearSwitchWarnings();
        SyncDynamicIsland();
    }

    public void EnableNearbyServiceWithCoupling(bool toQuickShare, bool enabled)
    {
        if (!enabled)
        {
            if (toQuickShare) Settings.QuickShareEnabled = false;
            else Settings.AirDropEnabled = false;
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: !toQuickShare);
            ClearSwitchWarnings();
            SyncDynamicIsland();
            return;
        }

        if (toQuickShare)
        {
            bool wasAirDrop = Settings.AirDropEnabled;
            bool wasAirPlay = Settings.AirPlayEnabled;
            Settings.ActiveNearbyService = "quickshare";
            Settings.QuickShareEnabled = true;
            Settings.AirDropEnabled = false;
            if (wasAirPlay)
            {
                Settings.AirPlayEnabled = false;
                AirPlay.EndSession();
            }
            string msg = (wasAirDrop, wasAirPlay) switch
            {
                (true, true) => "Apple AirDrop & AirPlay were turned off automatically — Android Nearby Share is now active.",
                (false, true) => "Apple AirPlay was turned off automatically — Android Nearby Share is now active.",
                (true, false) => "Apple AirDrop was turned off automatically — Android Nearby Share is now active.",
                _ => "",
            };
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: wasAirDrop && IsAirDropHardwareSupported);
            SetSwitchWarning(wasAirPlay ? msg : "", msg);
        }
        else
        {
            if (!IsAirDropHardwareSupported)
            {
                Settings.AirDropEnabled = false;
                SettingsStore.Save(Settings);
                ApplySettings(syncRadioMode: false);
                return;
            }
            bool wasQuickShare = Settings.QuickShareEnabled;
            bool wasCast = Settings.ChromecastEnabled;
            bool wasAirPlay = Settings.AirPlayEnabled;
            Settings.ActiveNearbyService = "airdrop";
            Settings.AirDropEnabled = true;
            Settings.AirDropMode = "ondemand";
            Settings.QuickShareEnabled = false;
            if (wasCast)
            {
                Settings.ChromecastEnabled = false;
                Chromecast.EndSession();
            }
            if (wasAirPlay)
            {
                Settings.AirPlayEnabled = false;
                AirPlay.EndSession();
            }
            string msg = (wasQuickShare, wasCast, wasAirPlay) switch
            {
                (true, true, _) => "Android Nearby Share & Chromecast were turned off automatically — Apple AirDrop is now active.",
                (_, _, true) => "Apple AirPlay was turned off automatically — AirDrop requires dedicated Wi-Fi.",
                (false, true, false) => "Android Chromecast was turned off automatically — Apple AirDrop is now active.",
                (true, false, false) => "Android Nearby Share was turned off automatically — Apple AirDrop is now active.",
                _ => "",
            };
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: false);
            SetSwitchWarning((wasCast || wasAirPlay) ? msg : "", msg);
            _ = ActivateAirDropAsync();
        }
    }

    async Task ActivateAirDropAsync()
    {
        try
        {
            _wakeAirDropOnReady = true;
            await WifiCoordinator.SyncCredentialsToServiceAsync();
            if (_isExiting || !Settings.AirDropEnabled || Settings.QuickShareEnabled || !IsAirDropHardwareSupported)
            {
                _wakeAirDropOnReady = false;
                return;
            }
            WifiCoordinator.UpdateServiceFlags(ServiceConnected, RadioOn, RadioState, Settings.AirDropEnabled, Settings.AirDropMode);
            await Service.SetModeAsync(Settings.AirDropMode);
            Service.SetPanelVisible(Settings.DynamicIslandEnabled);
            if (RadioOn)
            {
                _wakeAirDropOnReady = false;
                await RestartAirDropAsync();
            }
            else if (RadioState != "starting")
            {
                // Wake immediately after SetMode so On-Demand starts right away when toggled ON
                // (SetModeAsync completes before Supervisor publishes effectiveMode == "ondemand").
                Service.Wake(retry: true);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Write("airdrop", $"ActivateAirDropAsync failed: {ex.Message}");
        }
    }

    public void ApplySettings(bool syncRadioMode = false)
    {
        if (Settings.AirDropEnabled && Settings.QuickShareEnabled)
        {
            if (IsQuickShareMode) Settings.AirDropEnabled = false;
            else Settings.QuickShareEnabled = false;
        }
        WifiCoordinator.UpdateServiceFlags(ServiceConnected, RadioOn, RadioState, Settings.AirDropEnabled, Settings.AirDropMode);
        AirPlay.Apply(Settings);
        Chromecast.Apply(Settings);
        ApplyClipboardSettings();
        ApplyDynamicIslandSettings();
        if (Settings.QuickShareEnabled)
        {
            _wakeAirDropOnReady = false;
            _ = AirDrop.StopAsync();
            ClearProtocolPeers(isQuickShare: false);
            BeaconUnavailable = false;
            ContactsOnlyCount = 0;
            if (IsAirDropHardwareSupported)
            {
                Service.SetPanelVisible(false);
                if (syncRadioMode || RadioOn) _ = Service.SetModeAsync("off");
            }
            if (!QuickShare.Running) _ = RestartQuickShareAsync();
            else QuickShare.Look(Settings.DynamicIslandEnabled);
            SyncDynamicIsland();
            return;
        }

        _ = QuickShare.StopAsync();
        ClearProtocolPeers(isQuickShare: true);
        if (!IsAirDropHardwareSupported || !Settings.AirDropEnabled)
        {
            _wakeAirDropOnReady = false;
            if (IsAirDropHardwareSupported)
            {
                Service.SetPanelVisible(false);
                if (syncRadioMode || RadioOn) _ = Service.SetModeAsync("off");
            }
            _ = AirDrop.StopAsync();
            ClearProtocolPeers(isQuickShare: false);
            SyncDynamicIsland();
            return;
        }
        if (syncRadioMode) _ = ActivateAirDropAsync();
        else if (RadioOn)
        {
            Service.SetPanelVisible(Settings.DynamicIslandEnabled);
            if (AirDrop.Running) AirDrop.Apply(Settings);
            else _ = RestartAirDropAsync();
        }
        else
        {
            Service.SetPanelVisible(Settings.DynamicIslandEnabled);
        }
        SyncDynamicIsland();
    }

    void ApplyClipboardSettings()
    {
        if (Settings.ClipboardEnabled)
        {
            if (ClipboardServer.Start(Settings))
                ClipboardMdns.Start(Settings.ClipboardMdnsHost, Settings.DeviceName, ClipboardServer.Port);
            else
                ClipboardMdns.Stop();
        }
        else
        {
            ClipboardMdns.Stop();
            ClipboardServer.Stop();
        }
    }

    void WireClipboard()
    {
        RefreshClipboardCollection();
        ClipboardServer.Log += msg => AppLogger.Write("clipboard", msg);
        ClipboardServer.OnIncomingClipboardAsync = HandleIncomingClipboardAsync;
        ClipboardServer.OnProvideOutgoingAsync = ProvideOutgoingClipboardAsync;
        ClipboardServer.OnOutgoingServed = payload => Dispatcher.BeginInvoke(() => NotifyOutgoingClipboardServed(payload));
        ClipboardServer.OnGetHistory = () => ClipboardHistory.Snapshot();
        ClipboardServer.OnGetHistoryItemPayload = GetHistoryItemPayload;
        ClipboardServer.OnSessionsChanged = () => Dispatcher.BeginInvoke(SyncDynamicIsland);
        ClipboardServer.OnMobileCharging = (dev, on, pct) => Dispatcher.BeginInvoke(() =>
            BluetoothHub.ReportExternalChargingState(dev, on, pct));
        ClipboardServer.OnMobileMedia = (dev, title, artist, app, playing) => Dispatcher.BeginInvoke(() =>
            BluetoothMedia.UpdateExternalMobileMedia(dev ?? "Android", title ?? "", artist ?? "", app ?? "Phone", playing));
        _clipWatch = new ClipWatch(OnPcClipboardChanged);
    }

    void WirePlugins()
    {
        Plugins.Log += msg => AppLogger.Write("plugin", msg);
        Plugins.PluginsChanged += () => Dispatcher.BeginInvoke(SyncDynamicIsland);
        Plugins.PeerDiscovered += rec => Dispatcher.BeginInvoke(() =>
        {
            var fullId = $"plg:{rec.PluginId}:{rec.PeerId}";
            PeerRosterLogic.Upsert(Peers, fullId, rec.Name, rec.Model, $"plugin:{rec.Brand}");
            SyncDynamicIsland();
        });
        Plugins.PeerRemoved += (pluginId, peerId) => Dispatcher.BeginInvoke(() =>
        {
            var fullId = $"plg:{pluginId}:{peerId}";
            if (Peers.FirstOrDefault(p => p.Id == fullId) is { } p)
                Peers.Remove(p);
            SyncDynamicIsland();
        });
        Plugins.TransferUpdated += prog => Dispatcher.BeginInvoke(() =>
        {
            var fullPeerId = $"plg:{prog.PluginId}:{prog.PeerId}";
            var peer = Peers.FirstOrDefault(p => p.Id == fullPeerId);
            double pct = prog.TotalBytes > 0 ? Math.Clamp((double)prog.SentBytes * 100.0 / prog.TotalBytes, 0, 100) : (prog.Completed && prog.Ok ? 100 : 0);
            if (prog.Completed)
            {
                _sendJobs.Remove(prog.TransferId);
                if (peer is not null)
                {
                    peer.Busy = false;
                    peer.Progress = prog.Ok ? 100 : 0;
                    peer.SetStickyStatus(prog.Ok ? "Sent!" : prog.Message, TimeSpan.FromSeconds(5));
                }
                SetIslandSendState(false, "", "", 0, false);
                if (!prog.Ok && !string.IsNullOrWhiteSpace(prog.Message))
                    _tray?.ShowBalloonTip(4000, "AiroNotch Plugin", prog.Message, Forms.ToolTipIcon.Warning);
            }
            else
            {
                if (peer is not null)
                {
                    peer.Progress = pct;
                    peer.Status = $"{pct:0}%";
                }
                SetIslandSendState(true, $"Sending to {peer?.Name ?? "Device"}...", prog.Message, pct, false);
            }
            SyncDynamicIsland();
        });
        Plugins.NotifyRequested += (title, body) => Dispatcher.BeginInvoke(() =>
            _tray?.ShowBalloonTip(4000, title, body, Forms.ToolTipIcon.Info));
        Plugins.CallUpdated += rec => Dispatcher.BeginInvoke(() => BluetoothCalls.UpdateFromPlugin(rec));
        BluetoothCalls.CallChanged += call => Dispatcher.BeginInvoke(() =>
        {
            if (call is not null && string.Equals(call.State.ToString(), "Ringing", StringComparison.OrdinalIgnoreCase))
                BluetoothContacts.RecordCallEntry(call.PhoneNumber, call.CallerName, "Incoming");
            SyncDynamicIsland();
        });
        BluetoothHub.StateChanged += () => Dispatcher.BeginInvoke(() =>
        {
            if (!Settings.BluetoothEnabled)
            {
                BluetoothCalls.SetActivePhoneAddress(0);
                SyncDynamicIsland();
                return;
            }
            if (!BluetoothHub.IsSystemRadioOn)
            {
                if (!BluetoothHub.IsScanning && !_startupConnectionAnnounced && !_startupBtHandledByFlow)
                {
                    _startupConnectionAnnounced = true;
                    if (!_isExiting)
                        _dynamicIsland?.ShowBluetoothSystemOffNotice();
                }
                BluetoothCalls.SetActivePhoneAddress(0);
                SyncDynamicIsland();
                return;
            }
            var part = GetApprovedPartition();
            if (!BluetoothHub.IsScanning && !_startupConnectionAnnounced && !_startupBtHandledByFlow)
            {
                _startupConnectionAnnounced = true;
                var startupDev = part.Permitted.FirstOrDefault(d => d.Kind == "Phone")
                    ?? part.Permitted.FirstOrDefault();
                if (startupDev is not null && !_isExiting)
                {
                    _btStability.MarkConfirmed(BluetoothAccessProfile.NormalizeKey(startupDev.Name));
                    RememberConnectedBluetoothDevice(startupDev);
                    var name = startupDev.Name;
                    _ = Task.Run(async () =>
                    {
                        // Start normal first -> announce device Connected -> then show live battery badge
                        await Task.Delay(1100);
                        if (!_isExiting)
                            await Dispatcher.InvokeAsync(() => _dynamicIsland?.ShowBluetoothConnectionNotice(name, connected: true));
                        await Task.Delay(3400);
                        if (!_isExiting)
                        {
                            _startupBatteryReleased = true;
                            await Dispatcher.InvokeAsync(SyncDynamicIsland);
                        }
                    });
                }
                else
                {
                    _startupBatteryReleased = true;
                    if (!_startupAutoConnectAttempted && Settings.BluetoothAutoConnect && HasSavedBluetoothDevice() && !_isExiting)
                    {
                        _startupAutoConnectAttempted = true;
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(1200);
                            if (!_isExiting)
                                await Dispatcher.InvokeAsync(() => _ = TryAutoConnectPreviousBluetoothAsync(isRetry: false));
                        });
                    }
                }
            }

            var primaryPhone = GetPermittedPhone(part.Permitted, requireCalls: true)
                ?? GetPermittedPhone(part.Permitted);
            if (primaryPhone is not null && primaryPhone.SupportsCalls)
            {
                var stablePrimaryKey = BluetoothAccessProfile.NormalizeKey(primaryPhone.Name);
                RememberConnectedBluetoothDevice(primaryPhone);
                BluetoothCalls.SetActivePhoneAddress(primaryPhone.BluetoothAddress);
                if (_btStability.IsConfirmed(stablePrimaryKey) && _autoSyncedPhones.Add(primaryPhone.BluetoothAddress))
                    _ = SyncAllBluetoothOnConnectAsync();
            }
            else
            {
                BluetoothCalls.SetActivePhoneAddress(0);
            }
            _ = BluetoothMedia.RefreshAudioSinkAvailabilityAsync(GetMediaPermittedDevices(part.Permitted));
            SyncDynamicIsland();
        });
        BluetoothHub.SystemRadioChanged += radioOn => Dispatcher.BeginInvoke(() =>
        {
            if (!radioOn)
            {
                _btAutoConnecting = false;
                BluetoothCalls.ClearCall();
                BluetoothCalls.SetActivePhoneAddress(0);
                BluetoothContacts.ClearRecentCalls();
                _autoSyncedPhones.Clear();
                _unackedMissedUids.Clear();
                _unackedMissedExtra = 0;
                _missedBaselinePrimed = false;
                AppleAncs.Pause();
                _ = BluetoothMedia.RefreshAudioSinkAvailabilityAsync([]);
                if (Settings.BluetoothEnabled && !_isExiting && DateTime.UtcNow >= _suppressSysBtOffNoticeUntilUtc)
                    _dynamicIsland?.ShowBluetoothSystemOffNotice();
            }
            else if (Settings.BluetoothEnabled && !_isExiting)
            {
                AppleAncs.Resume();
                AppleAncs.Start();
                _ = BluetoothHub.ScanAsync();
            }
            SyncDynamicIsland();
        });
        BluetoothHub.ExclusiveDiscoveryChanged += active => Dispatcher.BeginInvoke(() => SetExclusiveBluetoothControl(forScan: active));
        BluetoothHub.DeviceDisconnected += dev => Dispatcher.BeginInvoke(() =>
        {
            if (!BluetoothAccessProfile.IsDevicePermitted(Settings, dev.Name, dev.BluetoothAddress, dev.Id))
            {
                AppLogger.Write("bluetooth", $"Ignored disconnect of unapproved Windows device: {dev.Name}");
                SyncDynamicIsland();
                return;
            }
            var stableKey = BluetoothAccessProfile.NormalizeKey(dev.Name);
            bool wasConfirmed = _btStability.RecordDisconnect(stableKey);
            RememberConnectedBluetoothDevice(dev);
            if (dev.BluetoothAddress != 0)
                _autoSyncedPhones.Remove(dev.BluetoothAddress);
            var part = GetApprovedPartition();
            if (!part.Permitted.Any(d => d.Kind == "Phone"))
            {
                BluetoothContacts.ClearRecentCalls();
                _unackedMissedUids.Clear();
                _unackedMissedExtra = 0;
                _missedBaselinePrimed = false;
            }
            if (!wasConfirmed)
            {
                AppLogger.Write("bluetooth", $"Suppressed transient disconnect bounce for {dev.Name}");
                SyncDynamicIsland();
                return;
            }
            var item = new IslandBluetoothNotificationItem(
                unchecked((uint)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                "Bluetooth",
                $"{dev.Name} Disconnected",
                "Device disconnected from PC",
                DateTime.Now.ToString("t"),
                false);
            _btNotifications.Insert(0, item);
            if (_btNotifications.Count > 4)
                _btNotifications.RemoveRange(4, _btNotifications.Count - 4);
            _dynamicIsland?.ShowBluetoothConnectionNotice(dev.Name, connected: false, allowRetry: HasSavedBluetoothDevice());
            SyncDynamicIsland();
            if (Settings.BluetoothEnabled && BluetoothHub.IsSystemRadioOn && Settings.BluetoothAutoConnect &&
                BluetoothAccessProfile.FindMatch(Settings.ApprovedBluetoothDevices, dev) is { AutoConnect: true } prof)
            {
                ScheduleDisconnectAutoReconnect(BluetoothAccessProfile.GetProfileKey(prof), dev.Name, stableKey);
            }
        });
        BluetoothHub.DeviceConnected += dev => Dispatcher.BeginInvoke(() =>
        {
            if (!BluetoothAccessProfile.IsDevicePermitted(Settings, dev.Name, dev.BluetoothAddress, dev.Id))
            {
                AppLogger.Write("bluetooth", $"Blocked unapproved Windows connection: {dev.Name} ({dev.Kind})");
                SyncDynamicIsland();
                return;
            }
            var stableKey = BluetoothAccessProfile.NormalizeKey(dev.Name);
            bool inPostDisconnect = _btStability.IsInPostDisconnectWindow(stableKey);
            bool devHasClassicOrLiveGatt =
                dev.Transport.Contains("Classic", StringComparison.OrdinalIgnoreCase) ||
                (AppleAncs.IsConnected &&
                 string.Equals(BluetoothAccessProfile.NormalizeKey(AppleAncs.ConnectedDeviceName), stableKey, StringComparison.Ordinal)) ||
                dev.BatteryPercent.HasValue;
            int dwellMs = _btStability.GetRequiredConfirmDwellMs(stableKey, devHasClassicOrLiveGatt);
            int gen = _btStability.BeginConnect(stableKey);
            _startupBatteryReleased = false;
            SyncDynamicIsland();
            _ = Task.Run(async () =>
            {
                // Confirm the connection remains stable past Windows Classic/BLE teardown bounces before announcing Connected
                await Task.Delay(dwellMs);
                if (_isExiting) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    var confirmedDev = GetApprovedPartition().Permitted.FirstOrDefault(d =>
                        d.Connected && string.Equals(BluetoothAccessProfile.NormalizeKey(d.Name), stableKey, StringComparison.Ordinal));
                    bool stillHealthy = confirmedDev is not null &&
                        (!inPostDisconnect ||
                         confirmedDev.Transport.Contains("Classic", StringComparison.OrdinalIgnoreCase) ||
                         confirmedDev.BatteryPercent.HasValue ||
                         (AppleAncs.IsConnected &&
                          string.Equals(BluetoothAccessProfile.NormalizeKey(AppleAncs.ConnectedDeviceName), stableKey, StringComparison.Ordinal)));
                    if (!stillHealthy || !_btStability.TryConfirm(stableKey, gen))
                    {
                        AppLogger.Write("bluetooth", $"Suppressed transient connect bounce for {dev.Name} (dwell={dwellMs}ms, postDisc={inPostDisconnect})");
                        return;
                    }
                    AppleAncs.ClearProbeCooldown(confirmedDev!.BluetoothAddress);
                    RememberConnectedBluetoothDevice(confirmedDev);
                    CancelDisconnectAutoReconnect();
                    _btAutoConnecting = false;
                    _btConnectingProfileKey = null;
                    _btConnectingDeviceName = null;
                    _btFailedProfileKey = null;
                    _btFailedReason = null;
                    BluetoothHub.StopLiveDiscovery();
                    SetExclusiveBluetoothControl(forScan: false, forPairing: false);
                    _dynamicIsland?.ShowBluetoothConnectionNotice(confirmedDev.Name, connected: true);
                    if (confirmedDev.SupportsCalls)
                    {
                        BluetoothCalls.SetActivePhoneAddress(confirmedDev.BluetoothAddress);
                        if (_autoSyncedPhones.Add(confirmedDev.BluetoothAddress))
                            _ = SyncAllBluetoothOnConnectAsync();
                    }
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(3400);
                        if (!_isExiting)
                        {
                            _startupBatteryReleased = true;
                            await Dispatcher.InvokeAsync(SyncDynamicIsland);
                        }
                    });
                    SyncDynamicIsland();
                });
            });
        });
        BluetoothHub.DeviceChargingChanged += (dev, justStarted) => Dispatcher.BeginInvoke(() =>
        {
            if (!BluetoothAccessProfile.IsDevicePermitted(Settings, dev.Name, dev.BluetoothAddress, dev.Id))
                return;
            var profile = BluetoothAccessProfile.FindMatch(Settings.ApprovedBluetoothDevices, dev);
            if (profile is { AllowMediaAndBattery: false })
                return;
            if (dev.BatteryPercent is int pct)
            {
                _dynamicIsland?.ShowMobileChargingEffect(dev.Name, pct, dev.ChargeDelta, justStarted);
                SyncDynamicIsland();
            }
        });
        BluetoothHub.ChargeTargetReached += (dev, pct) => Dispatcher.BeginInvoke(() =>
        {
            if (!BluetoothAccessProfile.IsDevicePermitted(Settings, dev.Name, dev.BluetoothAddress, dev.Id))
                return;
            var profile = BluetoothAccessProfile.FindMatch(Settings.ApprovedBluetoothDevices, dev);
            if (profile is { AllowMediaAndBattery: false })
                return;
            _dynamicIsland?.ShowBattery80Alert(dev.Name, pct);
            try
            {
                _tray?.ShowBalloonTip(5000, "Charging Target Reached", $"{dev.Name} reached {pct}% battery (80% charge complete).", Forms.ToolTipIcon.Info);
                AirDropSoundPlayer.PlayFileReceivedTone();
            }
            catch { }
            SyncDynamicIsland();
        });
        AppleAncs.DeviceAccessPredicate = (name, addr, id) =>
            BluetoothAccessProfile.IsDevicePermitted(Settings, name, addr, id);
        BluetoothCalls.CallFilterPredicate = rec =>
            IsDevicePermissionAllowed(rec.DeviceName, AppleAncs.ConnectedBluetoothAddress, perm: "calls");
        AppleAncs.Log += line => AppLogger.Write("ancs", line);
        AppleAncs.CallStateChanged += rec => Dispatcher.BeginInvoke(() =>
        {
            if (!IsDevicePermissionAllowed(rec.DeviceName, AppleAncs.ConnectedBluetoothAddress, perm: "calls"))
                return;
            if (rec.State == PluginCallState.Incoming)
            {
                if (!string.IsNullOrWhiteSpace(rec.CallerName)) _lastIncomingCallerName = rec.CallerName.Trim();
                if (!string.IsNullOrWhiteSpace(rec.PhoneNumber)) _lastIncomingCallerPhone = rec.PhoneNumber.Trim();
                BluetoothContacts.RecordCallEntry(rec.PhoneNumber, rec.CallerName, "Incoming");
            }
            else if (rec.State == PluginCallState.Idle)
            {
                _ = AutoRefreshRecentsAfterCallAsync();
            }
        });
        AppleAncs.NotificationReceived += n => Dispatcher.BeginInvoke(() =>
        {
            var devName = AppleAncs.ConnectedDeviceName;
            if (!IsDevicePermissionAllowed(devName, AppleAncs.ConnectedBluetoothAddress, perm: "notifications"))
                return;
            bool allowMsg = IsDevicePermissionAllowed(devName, AppleAncs.ConnectedBluetoothAddress, perm: "messages");
            var displayTitle = BluetoothContacts.ResolveContactName(n.Title);
            if (string.IsNullOrWhiteSpace(displayTitle))
                displayTitle = n.Title;
            var item = new IslandBluetoothNotificationItem(
                n.Uid, n.AppName, displayTitle, n.Message, n.ReceivedAtUtc.ToLocalTime().ToString("t"), n.IsMessage, n.IsSilent);
            _btNotifications.RemoveAll(x => x.Uid == item.Uid);
            _btNotifications.Insert(0, item);
            if (_btNotifications.Count > 4)
                _btNotifications.RemoveRange(4, _btNotifications.Count - 4);
            if (n.IsMessage && allowMsg)
                BluetoothMessages.AddIncomingFromNotification(displayTitle, n.Message, n.AppName, $"ancs-{n.Uid}", markUnread: true);
            if (n.CategoryId == AncsProtocol.CatMissedCall)
            {
                bool viewingRecents = _dynamicIsland?.IsViewingBtRecents == true;
                if (!n.IsPreExisting && !_ackedMissedUids.Contains(n.Uid) && !viewingRecents)
                    _unackedMissedUids.Add(n.Uid);

                var bestNum = !string.IsNullOrWhiteSpace(n.Subtitle) ? n.Subtitle : _lastIncomingCallerPhone;
                var bestName = !string.IsNullOrWhiteSpace(displayTitle) &&
                               !string.Equals(displayTitle, "Phone", StringComparison.OrdinalIgnoreCase) &&
                               !string.Equals(displayTitle, "Missed Call", StringComparison.OrdinalIgnoreCase)
                    ? displayTitle
                    : _lastIncomingCallerName;
                BluetoothContacts.RecordCallEntry(bestNum, bestName, "Missed");
                if (!n.IsPreExisting)
                    _ = AutoRefreshRecentsAfterCallAsync();
            }
            if (!n.IsPreExisting)
            {
                var otp = OtpExtractor.TryExtract(displayTitle, n.Message, n.AppName);
                if (otp is not null && allowMsg)
                    _dynamicIsland?.ShowOtpPopup(otp.Code, otp.Source, n.AppName);
                else
                    _dynamicIsland?.ShowBluetoothNotification(n.AppName, displayTitle, n.Message, n.IsMessage);
            }
            SyncDynamicIsland();
        });
        AppleAncs.NotificationRemoved += uid => Dispatcher.BeginInvoke(() =>
        {
            bool changed = _btNotifications.RemoveAll(x => x.Uid == uid) > 0;
            changed |= _unackedMissedUids.Remove(uid);
            BluetoothMessages.RemoveById($"ancs-{uid}");
            if (changed)
                SyncDynamicIsland();
        });
        BluetoothCalls.AttachAncs(AppleAncs);
        BluetoothHub.AttachAncs(AppleAncs);
        BluetoothMedia.Changed += () => _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        AppleAncs.BleConnectedHookAsync = BluetoothMedia.AttachBleDeviceAsync;
        AppleAncs.BlePollTickHookAsync = BluetoothMedia.PollTickAsync;
        AppleAncs.BleDisconnectedHook = () => BluetoothMedia.DetachBleDevice();
        BluetoothPairing.OnCompletedRefreshAsync = async (target, isPermRepair) =>
        {
            await BluetoothHub.ScanAsync(includeNearbyBleSweep: false);
            var matchedLive = BluetoothHub.Devices.FirstOrDefault(d =>
                (target.BluetoothAddress != 0 && d.BluetoothAddress == target.BluetoothAddress) ||
                (!string.IsNullOrWhiteSpace(target.Id) && string.Equals(d.Id, target.Id, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(BluetoothAccessProfile.NormalizeKey(d.Name), BluetoothAccessProfile.NormalizeKey(target.Name), StringComparison.Ordinal));
            var resolvedAddr = matchedLive?.BluetoothAddress is > 0 ? matchedLive.BluetoothAddress : target.BluetoothAddress;
            var resolvedKind = !string.IsNullOrWhiteSpace(matchedLive?.Kind) ? matchedLive.Kind : target.Kind;
            var resolvedName = !string.IsNullOrWhiteSpace(matchedLive?.Name) ? matchedLive.Name : target.Name;
            await Dispatcher.InvokeAsync(() =>
            {
                BluetoothAccessProfile.ApproveOrUpdate(
                    Settings.ApprovedBluetoothDevices,
                    matchedLive?.Id ?? target.Id,
                    resolvedName,
                    resolvedKind,
                    resolvedAddr,
                    target.IsBle);
                if (matchedLive is not null)
                    RememberConnectedBluetoothDevice(matchedLive);
                else
                    SettingsStore.Save(Settings);
                SyncDynamicIsland();
            });

            AppleAncs.Restart();
            SetExclusiveBluetoothControl(forPairing: false);
            var permitted = GetApprovedPartition().Permitted;
            var addrs = permitted
                .Where(d => d.BluetoothAddress != 0 && IsDevicePermissionAllowed(d.Name, d.BluetoothAddress, "messages"))
                .Select(d => d.BluetoothAddress)
                .ToArray();
            if (resolvedAddr != 0 && !addrs.Contains(resolvedAddr) &&
                IsDevicePermissionAllowed(resolvedName, resolvedAddr, "messages"))
            {
                addrs = [resolvedAddr, .. addrs];
            }
            bool cOk = true;
            bool mOk = true;
            if (addrs.Length > 0)
            {
                (cOk, _) = await BluetoothContacts.SyncFromBluetoothDevicesAsync(addrs);
                await BluetoothContacts.SyncRecentCallsAsync(addrs);
                (mOk, _) = await BluetoothMessages.SyncInboxAsync(addrs[0], BluetoothContacts.Contacts);
            }
            if (isPermRepair)
            {
                await Task.Delay(1200);
                if (!cOk && !mOk)
                    return "Phone declined Contacts & Messages. Tap Re-Pair to reset the bond and trigger the iPhone/Android permission prompt.";
                if (!cOk)
                    return "Contacts access still denied on phone. Enable Sync Contacts in phone Bluetooth settings or tap Re-Pair.";
                if (!mOk && !AppleAncs.IsConnected)
                    return "Enable 'Show Notifications' in your phone's Bluetooth settings for Messages, or tap Re-Pair.";
            }
            return null;
        };
        BluetoothPairing.StateChanged += st => Dispatcher.BeginInvoke(() =>
        {
            bool needsPairingCtrl = st.Stage is BtPairingStage.Pairing or BtPairingStage.ConfirmPinMatch or BtPairingStage.DisplayPin or BtPairingStage.ProvidePin or BtPairingStage.Connecting;
            if (needsPairingCtrl)
                BluetoothHub.StopLiveDiscovery();
            SetExclusiveBluetoothControl(forPairing: needsPairingCtrl);
            SyncDynamicIsland();
            if (st.Stage == BtPairingStage.Succeeded)
            {
                SetExclusiveBluetoothControl(forScan: false, forPairing: false);
                var capturedDev = st.DeviceName;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(3500);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (BluetoothPairing.State is { Stage: BtPairingStage.Succeeded } cur &&
                            string.Equals(cur.DeviceName, capturedDev, StringComparison.Ordinal))
                        {
                            BluetoothPairing.Cancel();
                            SyncDynamicIsland();
                        }
                    });
                });
            }
        });
        BluetoothContacts.Changed += () => Dispatcher.BeginInvoke(SyncDynamicIsland);
        BluetoothMessages.Changed += () => Dispatcher.BeginInvoke(SyncDynamicIsland);
        BluetoothContacts.LoadLocal();
        _startupBtHandledByFlow = true;
        _ = StartStartupBluetoothFlowAsync();
        _ = CheckPhoneLinkAtStartupAsync();
        Plugins.OnClipboardGet = () => Dispatcher.Invoke(() => PcClipboard.TryRead()?.Text);
        Plugins.OnClipboardSet = txt => Dispatcher.Invoke(() => { SuppressClipboardEcho(); PcClipboard.TryWriteText(txt); });
        Plugins.OnOpenUrl = url =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        };

        var route = LanNetworkHelper.InspectActiveRoute(WifiCoordinator.CurrentWindowsSsid);
        Plugins.StartEnabledPlugins(Settings, route.PrimaryIp ?? "");
    }

    async Task CheckPhoneLinkAtStartupAsync()
    {
        if (_isExiting || _isUiSelfTest || Settings.PhoneLinkPromptHandled) return;
        try
        {
            await Task.Delay(1500);
            if (_isExiting || Settings.PhoneLinkPromptHandled) return;
            var status = await PhoneLinkCleaner.DetectAsync();
            if (!status.NeedsAttention)
            {
                Settings.PhoneLinkPromptHandled = true;
                SettingsStore.Save(Settings);
                return;
            }
            await Dispatcher.InvokeAsync(() =>
            {
                if (_isExiting) return;
                var dlg = new PhoneLinkPromptDialog(
                    status,
                    async () =>
                    {
                        var res = await PhoneLinkCleaner.RemoveCompletelyAsync();
                        Settings.PhoneLinkPromptHandled = true;
                        SettingsStore.Save(Settings);
                        _ = BluetoothHub.ScanAsync();
                        return res;
                    },
                    () =>
                    {
                        Settings.PhoneLinkPromptHandled = true;
                        SettingsStore.Save(Settings);
                    });
                dlg.Show();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Write("phonelink", $"Startup check failed: {ex.Message}");
        }
    }

    async Task SyncAllBluetoothOnConnectAsync()
    {
        if (Interlocked.CompareExchange(ref _initialSyncRunning, 1, 0) != 0)
            return;

        Interlocked.Increment(ref _contactsSyncDepth);
        Interlocked.Increment(ref _recentsSyncDepth);
        Interlocked.Increment(ref _messagesSyncDepth);
        bool pbapDecremented = false;
        _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        try
        {
            using var pbapCts = new CancellationTokenSource(TimeSpan.FromSeconds(26));
            await BluetoothHub.ScanAsync(includeNearbyBleSweep: false, pbapCts.Token);
            var addrs = GetApprovedPartition().Permitted
                .Where(d => d.BluetoothAddress != 0 && IsDevicePermissionAllowed(d.Name, d.BluetoothAddress, "messages"))
                .Select(d => d.BluetoothAddress)
                .ToArray();

            try
            {
                if (addrs.Length > 0)
                {
                    await BluetoothContacts.SyncContactsAndRecentsAsync(addrs, pbapCts.Token);
                    await Dispatcher.InvokeAsync(EvaluateSyncedMissedCalls);
                }
            }
            finally
            {
                pbapDecremented = true;
                Interlocked.Decrement(ref _contactsSyncDepth);
                Interlocked.Decrement(ref _recentsSyncDepth);
                _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
            }

            if (addrs.Length > 0 && !_isExiting)
            {
                using var mapCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await SyncMessagesCoreAsync(mapCts.Token);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Initial sync failed: {ex.Message}");
        }
        finally
        {
            if (!pbapDecremented)
            {
                Interlocked.Decrement(ref _contactsSyncDepth);
                Interlocked.Decrement(ref _recentsSyncDepth);
            }
            Interlocked.Decrement(ref _messagesSyncDepth);
            Interlocked.Exchange(ref _initialSyncRunning, 0);
            _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        }
    }

    async Task SyncMessagesCoreAsync(CancellationToken ct)
    {
        try
        {
            var phone = GetPermittedPhone(GetApprovedPartition().Permitted, requireMessages: true);
            await BluetoothMessages.SyncInboxAsync(phone?.BluetoothAddress ?? 0, BluetoothContacts.Contacts, ct);
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Message sync failed: {ex.Message}");
        }
    }

    async Task SyncBluetoothContactsAsync()
    {
        Interlocked.Increment(ref _contactsSyncDepth);
        _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await BluetoothHub.ScanAsync(includeNearbyBleSweep: false, cts.Token);
            var addrs = GetApprovedPartition().Permitted
                .Where(d => d.BluetoothAddress != 0 && IsDevicePermissionAllowed(d.Name, d.BluetoothAddress, "messages"))
                .Select(d => d.BluetoothAddress)
                .ToArray();
            await BluetoothContacts.SyncFromBluetoothDevicesAsync(addrs, cts.Token);
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Contact sync failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Decrement(ref _contactsSyncDepth);
            _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        }
    }

    async Task SyncBluetoothRecentCallsAsync()
    {
        Interlocked.Increment(ref _recentsSyncDepth);
        _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(28));
            var addrs = GetApprovedPartition().Permitted
                .Where(d => d.BluetoothAddress != 0 && IsDevicePermissionAllowed(d.Name, d.BluetoothAddress, "messages"))
                .OrderByDescending(d => d.Kind == "Phone")
                .Select(d => d.BluetoothAddress)
                .ToArray();
            if (addrs.Length == 0)
            {
                await BluetoothHub.ScanAsync(includeNearbyBleSweep: false, cts.Token);
                addrs = GetApprovedPartition().Permitted
                    .Where(d => d.BluetoothAddress != 0 && IsDevicePermissionAllowed(d.Name, d.BluetoothAddress, "messages"))
                    .OrderByDescending(d => d.Kind == "Phone")
                    .Select(d => d.BluetoothAddress)
                    .ToArray();
            }
            await BluetoothContacts.SyncRecentCallsAsync(addrs, cts.Token);
            await Dispatcher.InvokeAsync(EvaluateSyncedMissedCalls);
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Recents sync failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Decrement(ref _recentsSyncDepth);
            _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        }
    }

    BluetoothPartitionResult GetApprovedPartition() =>
        BluetoothAccessProfile.Partition(Settings, BluetoothHub.Devices);

    BluetoothDeviceItem? GetPermittedPhone(
        IReadOnlyList<BluetoothDeviceItem> permitted,
        bool requireCalls = false,
        bool requireMessages = false)
    {
        foreach (var d in permitted)
        {
            if (!string.Equals(d.Kind, "Phone", StringComparison.OrdinalIgnoreCase)) continue;
            if (requireCalls && !IsDevicePermissionAllowed(d.Name, d.BluetoothAddress, "calls")) continue;
            if (requireMessages && !IsDevicePermissionAllowed(d.Name, d.BluetoothAddress, "messages")) continue;
            return d;
        }
        return null;
    }

    IReadOnlyList<BluetoothDeviceItem> GetMediaPermittedDevices(IReadOnlyList<BluetoothDeviceItem> permitted) =>
        permitted.Where(d => IsDevicePermissionAllowed(d.Name, d.BluetoothAddress, "media")).ToList();

    bool IsDevicePermissionAllowed(string? name, ulong btAddress, string perm, string id = "")
    {
        if (!Settings.StrictAppBluetoothProfileOnly)
            return true;
        var match = BluetoothAccessProfile.FindMatch(Settings.ApprovedBluetoothDevices, name, btAddress, id);
        if (match is null) return false;
        return perm switch
        {
            "calls" => match.AllowCalls,
            "messages" => match.AllowMessagesAndContacts,
            "notifications" => match.AllowNotifications,
            "media" => match.AllowMediaAndBattery,
            _ => true,
        };
    }

    bool HasSavedBluetoothDevice() =>
        BluetoothAccessProfile.SelectStartupTarget(Settings) is not null;

    void RememberConnectedBluetoothDevice(BluetoothDeviceItem dev)
    {
        if (dev is null || string.IsNullOrWhiteSpace(dev.Name) ||
            (dev.BluetoothAddress == 0 && string.IsNullOrWhiteSpace(dev.Id)) ||
            !BluetoothAccessProfile.IsDevicePermitted(Settings, dev.Name, dev.BluetoothAddress, dev.Id))
            return;

        // Keep Phone as primary auto-connect target unless no Phone has ever been saved.
        if (!string.Equals(dev.Kind, "Phone", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Settings.LastBluetoothKind, "Phone", StringComparison.OrdinalIgnoreCase) &&
            HasSavedBluetoothDevice())
            return;

        bool changed =
            Settings.LastBluetoothAddress != dev.BluetoothAddress ||
            !string.Equals(Settings.LastBluetoothName, dev.Name, StringComparison.Ordinal) ||
            !string.Equals(Settings.LastBluetoothId, dev.Id, StringComparison.Ordinal) ||
            !string.Equals(Settings.LastBluetoothKind, dev.Kind, StringComparison.OrdinalIgnoreCase);

        if (!changed) return;
        Settings.LastBluetoothAddress = dev.BluetoothAddress;
        Settings.LastBluetoothName = dev.Name.Trim();
        Settings.LastBluetoothId = dev.Id;
        Settings.LastBluetoothKind = string.IsNullOrWhiteSpace(dev.Kind) ? "Phone" : dev.Kind;
        Settings.LastBluetoothIsBle = dev.Transport.Contains("LE", StringComparison.OrdinalIgnoreCase);
        SettingsStore.Save(Settings);
    }

    async Task TryAutoConnectPreviousBluetoothAsync(bool isRetry, string? specificProfileKey = null)
    {
        if (_isExiting || !Settings.BluetoothEnabled || !BluetoothHub.IsSystemRadioOn)
        {
            if (Settings.BluetoothEnabled && !BluetoothHub.IsSystemRadioOn && !_isExiting)
                _dynamicIsland?.ShowBluetoothSystemOffNotice();
            return;
        }
        ApprovedBluetoothDevice? chosen = !string.IsNullOrWhiteSpace(specificProfileKey)
            ? Settings.ApprovedBluetoothDevices.FirstOrDefault(p =>
                string.Equals(BluetoothAccessProfile.GetProfileKey(p), specificProfileKey, StringComparison.OrdinalIgnoreCase))
            : BluetoothAccessProfile.SelectStartupTarget(Settings);
        if (chosen is null) return;

        var targetKey = BluetoothAccessProfile.GetProfileKey(chosen);
        if (_btAutoConnecting)
        {
            _dynamicIsland?.ShowBluetoothConnecting(chosen.Name);
            SyncDynamicIsland();
            return;
        }

        var target = new BtPairingTarget(
            chosen.Id,
            chosen.Name,
            chosen.Kind,
            chosen.BluetoothAddress,
            IsPaired: true,
            IsBle: chosen.IsBle);

        _btAutoConnecting = true;
        _btConnectingProfileKey = targetKey;
        _btConnectingDeviceName = target.Name;
        _btFailedProfileKey = null;
        _btFailedReason = null;
        _dynamicIsland?.ShowBluetoothConnecting(target.Name);
        SyncDynamicIsland();
        bool pairedFound = false;
        bool deviceReachable = false;
        string resolvedName = target.Name;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(14));
            AppleAncs.ClearProbeCooldown(target.BluetoothAddress);
            (pairedFound, deviceReachable, resolvedName) = await BluetoothPairingService.TryAutoConnectProfilesAsync(target, cts.Token);
            if (deviceReachable || target.IsBle)
                AppleAncs.Restart();

            int maxChecks = deviceReachable ? 3 : 1;
            for (int attempt = 0; attempt < maxChecks && !cts.IsCancellationRequested; attempt++)
            {
                await BluetoothHub.ScanAsync(includeNearbyBleSweep: false, cts.Token);
                var permitted = GetApprovedPartition().Permitted;
                var connectedDev = permitted.FirstOrDefault(d =>
                    d.Connected &&
                    (d.Transport.Contains("Classic", StringComparison.OrdinalIgnoreCase) ||
                     d.BatteryPercent.HasValue ||
                     (AppleAncs.IsConnected &&
                      string.Equals(BluetoothAccessProfile.NormalizeKey(AppleAncs.ConnectedDeviceName), BluetoothAccessProfile.NormalizeKey(d.Name), StringComparison.Ordinal))) &&
                    ((target.BluetoothAddress != 0 && d.BluetoothAddress == target.BluetoothAddress) ||
                     string.Equals(BluetoothAccessProfile.NormalizeKey(d.Name), BluetoothAccessProfile.NormalizeKey(resolvedName), StringComparison.Ordinal) ||
                     d.Kind == "Phone"));
                if (connectedDev is not null)
                {
                    _btStability.MarkConfirmed(BluetoothAccessProfile.NormalizeKey(connectedDev.Name));
                    RememberConnectedBluetoothDevice(connectedDev);
                    _btAutoConnecting = false;
                    _btConnectingProfileKey = null;
                    _btConnectingDeviceName = null;
                    _btFailedProfileKey = null;
                    _btFailedReason = null;
                    _startupBatteryReleased = false;
                    _dynamicIsland?.ShowBluetoothConnectionNotice(connectedDev.Name, connected: true);
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(3400);
                        if (!_isExiting)
                        {
                            _startupBatteryReleased = true;
                            await Dispatcher.InvokeAsync(SyncDynamicIsland);
                        }
                    });
                    SyncDynamicIsland();
                    return;
                }
                if (attempt + 1 < maxChecks)
                    await Task.Delay(900, cts.Token);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Auto-connect ({(isRetry ? "retry" : "startup")}) error: {ex.Message}");
        }
        finally
        {
            _btAutoConnecting = false;
            _btConnectingProfileKey = null;
            _btConnectingDeviceName = null;
        }

        if (_isExiting) return;

        bool alreadyConnected = GetApprovedPartition().Permitted.Any(d =>
            d.Connected && d.Kind == "Phone" &&
            (d.Transport.Contains("Classic", StringComparison.OrdinalIgnoreCase) || d.BatteryPercent.HasValue));
        if (!alreadyConnected)
        {
            var reason = !pairedFound
                ? "Not Paired"
                : (!deviceReachable ? "Connection Failed · Offline" : "Connection Failed");
            _btFailedProfileKey = targetKey;
            _btFailedReason = reason;
            _btFailedClearAtUtc = DateTime.UtcNow.AddSeconds(16);
            AppLogger.Write("bluetooth", $"Auto-connect ({(isRetry ? "retry" : "startup")}) failed for {resolvedName}: {reason}");
            _dynamicIsland?.ShowBluetoothRetryNotice(resolvedName, reason);
            SyncDynamicIsland();
            var clearAt = _btFailedClearAtUtc;
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(16.5));
                if (!_isExiting && _btFailedProfileKey == targetKey && _btFailedClearAtUtc == clearAt)
                {
                    _btFailedProfileKey = null;
                    _btFailedReason = null;
                    await Dispatcher.InvokeAsync(SyncDynamicIsland);
                }
            });
        }
        else
        {
            SyncDynamicIsland();
        }
    }

    void EvaluateSyncedMissedCalls()
    {
        var missed = BluetoothContacts.RecentCalls
            .Where(r => string.Equals(r.CallType, "Missed", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (!_missedBaselinePrimed || _dynamicIsland?.IsViewingBtRecents == true)
        {
            _missedBaselinePrimed = true;
            foreach (var r in missed)
                _seenMissedKeys.Add($"{r.Phone}:{r.RawTimestamp}");
            return;
        }
        foreach (var r in missed)
        {
            var key = $"{r.Phone}:{r.RawTimestamp}";
            if (_seenMissedKeys.Add(key))
                _unackedMissedExtra++;
        }
    }

    async Task AutoRefreshRecentsAfterCallAsync()
    {
        try
        {
            await Task.Delay(1400).ConfigureAwait(false);
            if (_isExiting || !Settings.BluetoothEnabled || !BluetoothHub.IsSystemRadioOn) return;
            await SyncBluetoothRecentCallsAsync().ConfigureAwait(false);
        }
        catch { }
    }

    async Task SyncBluetoothMessagesAsync()
    {
        Interlocked.Increment(ref _messagesSyncDepth);
        _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            await SyncMessagesCoreAsync(cts.Token);
        }
        finally
        {
            Interlocked.Decrement(ref _messagesSyncDepth);
            _ = Dispatcher.BeginInvoke(SyncDynamicIsland);
        }
    }

    async Task SendBluetoothMessageAsync(string recipient, string body)
    {
        var contact = BluetoothContacts.FindContact(recipient);
        var displayName = contact?.Name ?? BluetoothContacts.ResolveContactName(recipient);
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = recipient.Trim();
        var targetNum = contact?.Phone ?? recipient;

        _dynamicIsland?.ShowBluetoothOutgoingMessageNotice(displayName, body, isCompleted: false, ok: true);
        try
        {
            var phone = GetPermittedPhone(GetApprovedPartition().Permitted, requireMessages: true);
            if (phone is null || phone.BluetoothAddress == 0)
            {
                _dynamicIsland?.ShowBluetoothOutgoingMessageNotice(displayName, "Approve a phone inside AiroNotch to send messages.", isCompleted: true, ok: false);
                SyncDynamicIsland();
                return;
            }
            var (ok, _) = await BluetoothMessages.SendSmsAsync(phone.BluetoothAddress, targetNum, body);
            _dynamicIsland?.ShowBluetoothOutgoingMessageNotice(displayName, body, isCompleted: true, ok: ok);
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Send SMS failed: {ex.Message}");
            _dynamicIsland?.ShowBluetoothOutgoingMessageNotice(displayName, ex.Message, isCompleted: true, ok: false);
        }
        SyncDynamicIsland();
    }

    void SetExclusiveBluetoothControl(bool? forScan = null, bool? forPairing = null)
    {
        if (forScan.HasValue) _btControlForScan = forScan.Value;
        if (forPairing.HasValue) _btControlForPairing = forPairing.Value;
        // Only active in-app pairing/unpairing pauses ANCS & QuickShare; passive scans run alongside ANCS.
        bool wantExclusive = _btControlForPairing;
        if (wantExclusive == _btExclusiveActive) return;
        _btExclusiveActive = wantExclusive;
        if (wantExclusive)
        {
            AppLogger.Write("bluetooth", "Acquiring exclusive Bluetooth control for pairing");
            AppleAncs.Pause();
            QuickShare.SetBluetoothPausedForPairing(true);
        }
        else
        {
            AppLogger.Write("bluetooth", "Releasing exclusive Bluetooth control back to background services");
            QuickShare.SetBluetoothPausedForPairing(false);
            AppleAncs.Resume();
        }
    }

    Task RepairBluetoothPermissionsAsync()
    {
        try
        {
            var permitted = GetApprovedPartition().Permitted;
            var phone = permitted.FirstOrDefault(d => d.Kind == "Phone")
                ?? permitted.FirstOrDefault();
            if (phone is not null)
            {
                BluetoothPairing.BeginRequest(
                    new BtPairingTarget(
                        phone.Id,
                        phone.Name,
                        phone.Kind,
                        phone.BluetoothAddress,
                        IsPaired: true,
                        IsBle: phone.Transport.Contains("LE", StringComparison.OrdinalIgnoreCase)),
                    isPermissionRepair: true);
            }
            else
            {
                _ = BluetoothHub.ScanAsync(includeNearbyBleSweep: true);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Permission repair prompt failed: {ex.Message}");
        }
        SyncDynamicIsland();
        return Task.CompletedTask;
    }

    async Task RepairBluetoothAsync()
    {
        if (_isExiting || _isHealingBluetooth) return;
        _isHealingBluetooth = true;
        _repairStatusText = "Healing & refreshing Bluetooth connection...";
        SyncDynamicIsland();
        try
        {
            AppleAncs.ClearProbeCooldown();
            AppleAncs.Restart();
            if (Settings.QuickShareEnabled)
                await RestartQuickShareAsync();
            await BluetoothHub.ScanAsync(includeNearbyBleSweep: false);
            var permitted = GetApprovedPartition().Permitted;
            if (!permitted.Any(d => d.Connected && d.Kind == "Phone") &&
                BluetoothHub.IsSystemRadioOn &&
                Settings.BluetoothEnabled &&
                BluetoothAccessProfile.SelectStartupTarget(Settings) is not null)
            {
                await TryAutoConnectPreviousBluetoothAsync(isRetry: true);
            }
            else if (permitted.Any(d => d.Connected && d.SupportsCalls))
            {
                await SyncAllBluetoothOnConnectAsync();
            }
            _repairStatusText = $"Bluetooth refreshed ({GetApprovedPartition().Permitted.Count} connected)";
        }
        catch (Exception ex)
        {
            _repairStatusText = $"Bluetooth refresh failed: {ex.Message}";
        }
        finally
        {
            _isHealingBluetooth = false;
            SyncDynamicIsland();
        }
    }

    async Task StartStartupBluetoothFlowAsync()
    {
        try
        {
            await Task.Delay(350);
            if (_isExiting) return;

            bool btOn = await BluetoothHubService.CheckSystemRadioOnAsync();
            BluetoothHub.StartMonitoring();

            if (!btOn)
            {
                await BluetoothHub.ScanAsync(includeNearbyBleSweep: false);
                _startupConnectionAnnounced = true;
                _startupBatteryReleased = true;
                if (!_isExiting && DateTime.UtcNow >= _suppressSysBtOffNoticeUntilUtc)
                    await Dispatcher.InvokeAsync(() => _dynamicIsland?.ShowBluetoothSystemOffNotice());
                await Dispatcher.InvokeAsync(SyncDynamicIsland);
                return;
            }

            if (!Settings.BluetoothEnabled)
            {
                BluetoothHub.ClearStateForDisabled();
                _startupConnectionAnnounced = true;
                _startupBatteryReleased = true;
                await Dispatcher.InvokeAsync(SyncDynamicIsland);
                return;
            }

            // 1) Show "Bluetooth · On" in relaxed island first
            var shownAt = DateTime.UtcNow;
            await Dispatcher.InvokeAsync(() =>
            {
                _dynamicIsland?.ShowBluetoothRadioOnNotice();
                SyncDynamicIsland();
            });

            // 2) Scan connected devices & start ANCS while "Bluetooth · On" is displayed
            AppleAncs.Start();
            await BluetoothHub.ScanAsync(includeNearbyBleSweep: false);

            var remaining = TimeSpan.FromMilliseconds(1750) - (DateTime.UtcNow - shownAt);
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining);
            if (_isExiting || !BluetoothHub.IsSystemRadioOn) return;

            // 3) Either confirm already-connected approved device OR begin connecting recent paired device
            BluetoothDeviceItem[]? snapshotPermitted = null;
            await Dispatcher.InvokeAsync(() =>
            {
                _startupConnectionAnnounced = true;
                var part = GetApprovedPartition();
                snapshotPermitted = part.Permitted.ToArray();
            });

            var startupDev = snapshotPermitted?.FirstOrDefault(d => d.Kind == "Phone")
                ?? snapshotPermitted?.FirstOrDefault();
            if (startupDev is not null && !_isExiting)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _btStability.MarkConfirmed(BluetoothAccessProfile.NormalizeKey(startupDev.Name));
                    RememberConnectedBluetoothDevice(startupDev);
                    _dynamicIsland?.ShowBluetoothConnectionNotice(startupDev.Name, connected: true);
                    if (startupDev.SupportsCalls)
                    {
                        BluetoothCalls.SetActivePhoneAddress(startupDev.BluetoothAddress);
                        if (_autoSyncedPhones.Add(startupDev.BluetoothAddress))
                            _ = SyncAllBluetoothOnConnectAsync();
                    }
                });
                await Task.Delay(3200);
                if (!_isExiting)
                {
                    _startupBatteryReleased = true;
                    await Dispatcher.InvokeAsync(SyncDynamicIsland);
                }
            }
            else
            {
                _startupBatteryReleased = true;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!_startupAutoConnectAttempted && Settings.BluetoothAutoConnect && HasSavedBluetoothDevice() && !_isExiting)
                    {
                        _startupAutoConnectAttempted = true;
                        _ = TryAutoConnectPreviousBluetoothAsync(isRetry: false);
                    }
                    SyncDynamicIsland();
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Startup Bluetooth flow error: {ex.Message}");
        }
        finally
        {
            _startupBtHandledByFlow = false;
        }
    }

    void CancelDisconnectAutoReconnect()
    {
        CancellationTokenSource? old;
        lock (_reconnectGate)
        {
            old = _btReconnectCts;
            _btReconnectCts = null;
        }
        try { old?.Cancel(); old?.Dispose(); } catch { }
    }

    void ScheduleDisconnectAutoReconnect(string profileKey, string deviceName, string stableKey)
    {
        CancelDisconnectAutoReconnect();
        var cts = new CancellationTokenSource();
        lock (_reconnectGate) { _btReconnectCts = cts; }
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            int[] delaysMs = [6500, 15000, 30000];
            foreach (var delay in delaysMs)
            {
                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch { break; }
                if (ct.IsCancellationRequested || _isExiting) break;
                if (!Settings.BluetoothEnabled || !BluetoothHub.IsSystemRadioOn || !Settings.BluetoothAutoConnect) break;

                bool stillApprovedAuto = Settings.ApprovedBluetoothDevices.Any(p =>
                    p.AutoConnect && string.Equals(BluetoothAccessProfile.GetProfileKey(p), profileKey, StringComparison.OrdinalIgnoreCase));
                if (!stillApprovedAuto) break;

                bool alreadyBack = false;
                await Dispatcher.InvokeAsync(() =>
                {
                    alreadyBack = GetApprovedPartition().Permitted.Any(d =>
                        d.Connected && string.Equals(BluetoothAccessProfile.NormalizeKey(d.Name), stableKey, StringComparison.Ordinal));
                });
                if (alreadyBack || _btStability.IsConfirmed(stableKey)) break;

                AppLogger.Write("bluetooth", $"Auto-reconnect after disconnect attempt for {deviceName}");
                var profile = Settings.ApprovedBluetoothDevices.FirstOrDefault(p =>
                    string.Equals(BluetoothAccessProfile.GetProfileKey(p), profileKey, StringComparison.OrdinalIgnoreCase));
                if (profile is null) break;

                var target = new BtPairingTarget(profile.Id, profile.Name, profile.Kind, profile.BluetoothAddress, IsPaired: true, IsBle: profile.IsBle);
                var (_, reachable, _) = await BluetoothPairingService.TryAutoConnectProfilesAsync(target, ct).ConfigureAwait(false);
                if (reachable && !ct.IsCancellationRequested)
                {
                    AppleAncs.Restart();
                    await BluetoothHub.ScanAsync(includeNearbyBleSweep: false, ct).ConfigureAwait(false);
                    bool confirmedNow = false;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        confirmedNow = GetApprovedPartition().Permitted.Any(d =>
                            d.Connected && string.Equals(BluetoothAccessProfile.NormalizeKey(d.Name), stableKey, StringComparison.Ordinal));
                    });
                    if (confirmedNow) break;
                }
            }
        }, ct);
    }

    async Task TurnOnSystemBluetoothAsync(bool notifyIfAlreadyConnected = true)
    {
        if (_isExiting) return;
        _isTogglingBtRadio = true;
        SyncDynamicIsland();
        bool ok = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            ok = await BluetoothHubService.SetSystemRadioOnAsync(true, cts.Token);
            if (ok)
            {
                if (!Settings.BluetoothEnabled)
                {
                    Settings.BluetoothEnabled = true;
                    SettingsStore.Save(Settings);
                }
                AppleAncs.ClearProbeCooldown();
                AppleAncs.Resume();
                AppleAncs.Start();
                BluetoothHub.StartMonitoring();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"TurnOnSystemBluetoothAsync failed: {ex.Message}");
        }
        finally
        {
            // Clear switch spinner immediately once the Windows Bluetooth radio toggle completes
            _isTogglingBtRadio = false;
            SyncDynamicIsland();
        }

        if (_isExiting) return;
        if (!ok)
        {
            _dynamicIsland?.ShowBluetoothSystemOffNotice();
            SyncDynamicIsland();
            return;
        }

        try
        {
            await BluetoothHub.ScanAsync(includeNearbyBleSweep: false);
            if (BluetoothAccessProfile.SelectStartupTarget(Settings) is not null &&
                GetApprovedPartition().Permitted.Count == 0 &&
                Settings.BluetoothAutoConnect)
            {
                await TryAutoConnectPreviousBluetoothAsync(isRetry: true);
            }
            else if (notifyIfAlreadyConnected)
            {
                _dynamicIsland?.ShowBluetoothRadioOnNotice();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Write("bluetooth", $"Post-enable Bluetooth connect failed: {ex.Message}");
        }
        SyncDynamicIsland();
    }

    async Task SetSystemBluetoothEnabledAsync(bool enabled)
    {
        if (_isExiting) return;
        if (enabled)
        {
            await TurnOnSystemBluetoothAsync(notifyIfAlreadyConnected: true);
            return;
        }

        _isTogglingBtRadio = true;
        SyncDynamicIsland();
        CancelDisconnectAutoReconnect();
        try
        {
            _suppressSysBtOffNoticeUntilUtc = DateTime.UtcNow.AddSeconds(4);
            _btAutoConnecting = false;
            _btConnectingProfileKey = null;
            _btConnectingDeviceName = null;
            _btFailedProfileKey = null;
            _btFailedReason = null;
            BluetoothHub.StopLiveDiscovery();
            AppleAncs.Pause();
            BluetoothCalls.ClearCall();
            BluetoothCalls.SetActivePhoneAddress(0);
            BluetoothContacts.ClearRecentCalls();
            _autoSyncedPhones.Clear();
            _unackedMissedUids.Clear();
            _unackedMissedExtra = 0;
            _missedBaselinePrimed = false;
            _ = BluetoothMedia.RefreshAudioSinkAvailabilityAsync([]);

            bool radioTurnedOff = false;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                radioTurnedOff = await BluetoothHubService.SetSystemRadioOnAsync(false, cts.Token);
            }
            catch (Exception ex)
            {
                AppLogger.Write("bluetooth", $"SetSystemRadioOnAsync(false) failed: {ex.Message}");
            }

            if (!radioTurnedOff)
            {
                BluetoothHub.StopMonitoring();
                BluetoothHub.ClearStateForDisabled();
                Settings.BluetoothEnabled = false;
                SettingsStore.Save(Settings);
            }
            else
            {
                if (!Settings.BluetoothEnabled)
                {
                    Settings.BluetoothEnabled = true;
                    SettingsStore.Save(Settings);
                }
                await BluetoothHub.ScanAsync(includeNearbyBleSweep: false);
            }
        }
        finally
        {
            _isTogglingBtRadio = false;
            SyncDynamicIsland();
        }
    }

    async Task RepairWifiAsync()
    {
        if (_isExiting) return;
        _repairStatusText = "Repairing Wi-Fi & discovery services...";
        SyncDynamicIsland();
        try
        {
            RefreshWifiCompatibility();
            if (!IsServiceWifiManaged)
                await WifiCoordinator.RefreshWindowsWifiAsync(forceScan: true);
            else
                Service.ReconnectNow();
            await ReconcileLanServicesAsync(forceMdnsRejoin: true);
            if (!Settings.QuickShareEnabled && Settings.AirDropEnabled && IsAirDropHardwareSupported && RadioOn)
                await RestartAirDropAsync();
            _repairStatusText = "Wi-Fi & LAN discovery services repaired";
        }
        catch (Exception ex)
        {
            _repairStatusText = $"Wi-Fi repair failed: {ex.Message}";
        }
        SyncDynamicIsland();
    }

    async Task FullRepairAsync()
    {
        if (_isExiting) return;
        _repairStatusText = "Running full system repair...";
        SyncDynamicIsland();
        try
        {
            if (ClipboardServer.IsRunning) ClipboardMdns.RefreshNetwork(forceRejoin: true);
            await RepairWifiAsync();
            await RepairBluetoothAsync();
            _repairStatusText = "Full repair completed (Wi-Fi + Bluetooth)";
        }
        catch (Exception ex)
        {
            _repairStatusText = $"Full repair error: {ex.Message}";
        }
        SyncDynamicIsland();
    }

    void OnPcClipboardChanged(uint seq)
    {
        if (!Settings.ClipboardEnabled || !Settings.ClipboardAutoCapturePc) return;
        if (seq == _suppressClipSeq || DateTime.UtcNow < _suppressClipUntilUtc) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => CapturePcClipboardNow(silent: true));
    }

    void SuppressClipboardEcho()
    {
        _suppressClipSeq = ClipWatch.SequenceNumber();
        _suppressClipUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
    }

    public void CapturePcClipboardNow(bool silent = false)
    {
        var captured = PcClipboard.TryRead();
        if (captured is null) return;
        if (captured.Kind is "Image" or "File")
        {
            ClipboardHistory.AddBinary("PC", captured.Kind, captured.FileName ?? "clipboard.bin", captured.ContentType, captured.Data);
        }
        else
        {
            ClipboardHistory.AddText("PC", captured.Text, captured.Rtf);
        }
        RefreshClipboardCollection();
        if (!silent)
        {
            _dynamicIsland?.ShowCompactClipboardNotice($"Clipboard : Copied ({captured.Kind})", isOutgoing: false);
            AppLogger.Write("clipboard", $"Captured PC clipboard ({captured.Kind})");
        }
    }

    public ClipboardItem? StageTextForMobile(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var item = ClipboardHistory.AddText("PC", text);
        if (Settings.ClipboardAutoCopy)
        {
            SuppressClipboardEcho();
            PcClipboard.TryWriteText(item.TextContent);
            _suppressClipSeq = ClipWatch.SequenceNumber();
        }
        RefreshClipboardCollection();
        _dynamicIsland?.ShowClipboardNotice(new IslandClipboardItem(
            "PC",
            item.Kind,
            item.Title,
            item.Title,
            item.IsLink ? item.TextContent : null,
            item.IsLink,
            IsOutgoing: true));
        return item;
    }

    void NotifyOutgoingClipboardServed(ClipboardOutgoingPayload payload)
    {
        if ((DateTime.UtcNow - _lastOutgoingClipNoticeUtc) < TimeSpan.FromMilliseconds(1600)) return;
        _lastOutgoingClipNoticeUtc = DateTime.UtcNow;

        bool isText = payload.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase);
        string kind = !isText
            ? (!string.IsNullOrWhiteSpace(payload.FileName) && payload.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "Image" : "File")
            : "Text";
        string preview = payload.FileName ?? "";
        bool isLink = false;
        if (isText)
        {
            var raw = System.Text.Encoding.UTF8.GetString(payload.Data).Trim();
            var line = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? raw;
            preview = line.Length > 72 ? line[..71] + "…" : line;
            isLink = Uri.TryCreate(line, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
            if (isLink) kind = "Link";
        }
        if (string.IsNullOrWhiteSpace(preview)) preview = $"{payload.Data.Length:N0} B";
        _dynamicIsland?.ShowClipboardNotice(new IslandClipboardItem(
            "PC",
            kind,
            preview,
            preview,
            isLink ? preview : null,
            isLink,
            IsOutgoing: true));
    }

    public void CopyHistoryItemToPc(ClipboardItem item)
    {
        SuppressClipboardEcho();
        if (item.Kind is "Image" or "File")
        {
            var data = !string.IsNullOrWhiteSpace(item.SavedFilePath) && File.Exists(item.SavedFilePath)
                ? File.ReadAllBytes(item.SavedFilePath)
                : [];
            PcClipboard.TryWriteImageOrFile(data, item.SavedFilePath ?? "", item.Kind == "Image");
        }
        else
        {
            PcClipboard.TryWriteText(item.TextContent, item.RtfContent);
        }
        _suppressClipSeq = ClipWatch.SequenceNumber();
    }

    public static void OpenHistoryItem(ClipboardItem item)
    {
        try
        {
            if (item.IsLink)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.TextContent) { UseShellExecute = true });
            else if (!string.IsNullOrWhiteSpace(item.SavedFilePath) && File.Exists(item.SavedFilePath))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.SavedFilePath) { UseShellExecute = true });
        }
        catch { }
    }

    public void ClearClipboardHistory()
    {
        ClipboardHistory.Clear();
        RefreshClipboardCollection();
    }

    public void RegenerateClipboardToken()
    {
        Settings.ClipboardToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        SettingsStore.Save(Settings);
        ClipboardServer.UpdateMetadata(Settings);
        SyncDynamicIsland();
    }

    void RefreshClipboardCollection()
    {
        var items = ClipboardHistory.Snapshot();
        ClipboardItems.Clear();
        foreach (var it in items) ClipboardItems.Add(it);
        SyncDynamicIsland();
    }

    Task<ClipboardIncomingResult> HandleIncomingClipboardAsync(ClipboardIncomingPayload payload)
    {
        return Dispatcher.InvokeAsync(() =>
        {
            if (payload.Kind is "Image" or "File")
            {
                var saveSubdir = payload.Kind == "File" ? Path.Combine(Settings.SaveFolder, "Clipboard") : null;
                var item = ClipboardHistory.AddBinary("iPhone", payload.Kind, payload.FileName ?? "clipboard.bin", payload.ContentType, payload.Data, saveSubdir);
                if (Settings.ClipboardAutoCopy)
                {
                    SuppressClipboardEcho();
                    PcClipboard.TryWriteImageOrFile(payload.Data, item.SavedFilePath ?? "", payload.Kind == "Image");
                    _suppressClipSeq = ClipWatch.SequenceNumber();
                }
                RefreshClipboardCollection();
                NotifyClipboardToast($"iPhone sent {payload.Kind}", item.Title);
                _dynamicIsland?.ShowClipboardNotice(new IslandClipboardItem("iPhone", payload.Kind, item.Title, item.Title, null, false));
                return new ClipboardIncomingResult(true, payload.Kind == "Image"
                    ? $"Image copied to {Settings.DeviceName}"
                    : $"Saved {item.Title} on {Settings.DeviceName}");
            }

            var textItem = ClipboardHistory.AddText("iPhone", payload.Text, payload.Kind == "RichText" ? payload.Text : null);
            bool copied = false;
            if (Settings.ClipboardAutoCopy)
            {
                SuppressClipboardEcho();
                copied = PcClipboard.TryWriteText(textItem.TextContent, textItem.RtfContent);
                _suppressClipSeq = ClipWatch.SequenceNumber();
            }

            bool opened = false;
            if (Settings.ClipboardAutoOpenLinks && textItem.IsLink)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(textItem.TextContent) { UseShellExecute = true });
                    opened = true;
                }
                catch { }
            }

            RefreshClipboardCollection();
            NotifyClipboardToast(opened ? "Opened link from iPhone" : "Clipboard from iPhone", textItem.Title);
            _dynamicIsland?.ShowClipboardNotice(new IslandClipboardItem(
                "iPhone",
                textItem.Kind,
                textItem.Title,
                textItem.Title,
                textItem.IsLink ? textItem.TextContent : null,
                textItem.IsLink));

            var reply = (opened, copied) switch
            {
                (true, true) => $"Copied & opened link on {Settings.DeviceName}",
                (true, false) => $"Opened link on {Settings.DeviceName}",
                (false, true) => $"Copied to {Settings.DeviceName}",
                _ => $"Saved to {Settings.DeviceName} clipboard history",
            };
            return new ClipboardIncomingResult(true, reply);
        }).Task;
    }

    Task<ClipboardOutgoingPayload?> ProvideOutgoingClipboardAsync()
    {
        return Dispatcher.InvokeAsync<ClipboardOutgoingPayload?>(() =>
        {
            if (Settings.ClipboardAutoCapturePc || ClipboardHistory.Latest() is null)
            {
                var live = PcClipboard.TryRead();
                if (live is not null)
                    return new ClipboardOutgoingPayload(live.Data, live.ContentType, live.FileName);
            }
            if (ClipboardHistory.Latest() is { } item)
                return GetHistoryItemPayload(item.Id);
            return null;
        }).Task;
    }

    ClipboardOutgoingPayload? GetHistoryItemPayload(string id)
    {
        var item = ClipboardHistory.Snapshot().FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (item is null) return null;
        if (item.Kind is "Image" or "File")
        {
            if (string.IsNullOrWhiteSpace(item.SavedFilePath) || !File.Exists(item.SavedFilePath)) return null;
            return new ClipboardOutgoingPayload(File.ReadAllBytes(item.SavedFilePath), item.ContentType, item.FileName);
        }
        return new ClipboardOutgoingPayload(System.Text.Encoding.UTF8.GetBytes(item.TextContent ?? ""), "text/plain; charset=utf-8");
    }

    void NotifyClipboardToast(string title, string body)
    {
        try
        {
            _lastBalloonTab = "clipboard";
            _tray?.ShowBalloonTip(5000, title, string.IsNullOrWhiteSpace(body) ? "Received clipboard item" : body, Forms.ToolTipIcon.Info);
            AirDropSoundPlayer.PlayFileReceivedTone();
        }
        catch { }
    }

    async Task RestartAirDropAsync()
    {
        if (_isExiting || _restartingAirDrop || Settings.QuickShareEnabled || !Settings.AirDropEnabled || !IsAirDropHardwareSupported) return;
        _restartingAirDrop = true;
        try
        {
            await QuickShare.StopAsync();
            await AirDrop.StopAsync();
            if (_isExiting || Settings.QuickShareEnabled || !Settings.AirDropEnabled) return;

            // Wait briefly for awdl0 interface to attach so AirDrop doesn't spin with "no Apple ID identity"
            _awdlIndex = await Task.Run(AirDropEngine.GetAwdlInterfaceIndex);
            for (int wait = 0; wait < 12 && _awdlIndex < 0 && !_isExiting && Settings.AirDropEnabled && !Settings.QuickShareEnabled; wait++)
            {
                if (!RadioOn && RadioState != "starting") break;
                await Task.Delay(250);
                _awdlIndex = await Task.Run(AirDropEngine.GetAwdlInterfaceIndex);
            }
            if (_isExiting || Settings.QuickShareEnabled || !Settings.AirDropEnabled || (!RadioOn && _awdlIndex < 0))
                return;

            await AirDrop.StartAsync(Settings);
            if (_isExiting || Settings.QuickShareEnabled || !Settings.AirDropEnabled)
            {
                await AirDrop.StopAsync();
                return;
            }
            if (Settings.DynamicIslandEnabled)
                AirDrop.Look(true);
        }
        catch (Exception ex)
        {
            AppLogger.Write("airdrop", $"Start failed: {ex.Message}");
        }
        finally
        {
            _restartingAirDrop = false;
        }
    }

    async Task RestartQuickShareAsync()
    {
        if (_isExiting || _restartingQuickShare || Settings.AirDropEnabled || !Settings.QuickShareEnabled) return;
        if (RuntimeLocator.FindQuickShareExe() is null) return;
        _restartingQuickShare = true;
        try
        {
            await AirDrop.StopAsync();
            await QuickShare.StopAsync();
            if (_isExiting || Settings.AirDropEnabled || !Settings.QuickShareEnabled) return;
            await QuickShare.StartAsync(Settings);
            if (_isExiting || Settings.AirDropEnabled || !Settings.QuickShareEnabled)
            {
                await QuickShare.StopAsync();
                return;
            }
            if (Settings.DynamicIslandEnabled)
                QuickShare.Look(true);
            SyncDynamicIsland();
        }
        catch (Exception ex)
        {
            AppLogger.Write("quickshare", $"Start failed: {ex.Message}");
        }
        finally
        {
            _restartingQuickShare = false;
        }
    }

    void OnNetworkChanged(object? sender, EventArgs e)
    {
        _internetMonitor.TriggerProbe();
        ScheduleNetworkReconcile();
    }

    void OnNetworkAvailabilityChanged(object? sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e)
    {
        _internetMonitor.TriggerProbe();
        ScheduleNetworkReconcile();
    }

    void ScheduleNetworkReconcile()
    {
        if (_isExiting) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isExiting) return;
            _pendingForceMdns = true;
            _netDebounceTimer?.Stop();
            _netDebounceTimer?.Start();
        });
    }

    async Task ReconcileLanServicesAsync(bool forceMdnsRejoin)
    {
        if (_isExiting) return;
        if (!IsServiceWifiManaged)
            await WifiCoordinator.RefreshWindowsWifiAsync(forceScan: false);

        var currentRoute = LanNetworkHelper.InspectActiveRoute(WifiCoordinator.CurrentWindowsSsid);
        bool airdropHoldingCard = !IsQuickShareMode && Settings.AirDropEnabled &&
                                  (RadioOn || string.Equals(RadioState, "starting", StringComparison.OrdinalIgnoreCase));
        var switchEvent = !airdropHoldingCard && DateTime.UtcNow >= _networkWatchArmedAtUtc && _lastObservedRoute is { } prevRoute
            ? LanNetworkHelper.ClassifyRouteSwitch(prevRoute, currentRoute)
            : null;
        if (!string.Equals(currentRoute.TransportKind, "Offline", StringComparison.Ordinal))
            _lastObservedRoute = currentRoute;

        bool autoRepair = Settings.AutoRepairOnNetworkSwitch;
        var actions = new List<NetworkRepairItem>();

        string lanIp = string.IsNullOrWhiteSpace(currentRoute.PrimaryIp)
            ? (AirPlayEngine.FindPrimaryLanIpv4() ?? "")
            : currentRoute.PrimaryIp;

        if (Settings.ClipboardEnabled)
        {
            if (autoRepair && !ClipboardServer.IsRunning)
            {
                ApplyClipboardSettings();
                actions.Add(new("Clipboard Sync", $"Restarted & bound on {(string.IsNullOrEmpty(lanIp) ? "LAN" : lanIp)}"));
            }
            else if (ClipboardServer.IsRunning && (forceMdnsRejoin || switchEvent is not null))
            {
                ClipboardMdns.RefreshNetwork(forceRejoin: true);
                if (!string.IsNullOrEmpty(lanIp))
                    actions.Add(new("Clipboard Sync", $"Rebound mDNS & portal to {lanIp}"));
            }
        }

        if (Settings.AirPlayEnabled && string.IsNullOrWhiteSpace(AirPlay.ActiveDeviceName))
        {
            if (autoRepair && !AirPlay.IsRunning)
            {
                AppLogger.Write("airplay", $"Auto-starting AirPlay receiver on {lanIp}");
                AirPlay.Apply(Settings);
                actions.Add(new("Apple · AirPlay", $"Auto-started receiver on {lanIp}"));
            }
            else if (AirPlay.IsRunning && (!string.Equals(lanIp, AirPlay.ActiveLanIp, StringComparison.Ordinal) || forceMdnsRejoin || (autoRepair && switchEvent is not null)))
            {
                AppLogger.Write("airplay", $"Reannouncing AirPlay mDNS ({AirPlay.ActiveLanIp} -> {lanIp})");
                AirPlay.Reannounce(lanIp);
                actions.Add(new("Apple · AirPlay", $"Reannounced on {currentRoute.TransportKind} ({lanIp})"));
            }
        }

        string castIp = string.IsNullOrWhiteSpace(lanIp) ? "127.0.0.1" : lanIp;
        if (Settings.ChromecastEnabled && !Settings.AirDropEnabled && !Settings.AirPlayEnabled &&
            string.IsNullOrWhiteSpace(Chromecast.ActiveDeviceName) &&
            ((autoRepair && !Chromecast.IsRunning) || !string.Equals(castIp, Chromecast.ActiveLanIp, StringComparison.Ordinal) || (autoRepair && switchEvent is not null)))
        {
            AppLogger.Write("chromecast", $"Primary LAN IP changed ({Chromecast.ActiveLanIp} -> {castIp}); rebinding Chromecast");
            Chromecast.Apply(Settings);
            actions.Add(new("Android · Chromecast", $"Rebound receiver to {castIp}"));
        }

        if (Settings.QuickShareEnabled)
        {
            var lanSig = QuickShareEngine.GetLanNetworkSignature();
            if ((autoRepair && !QuickShare.Running) || !string.Equals(QuickShare.ActiveNetworkSignature, lanSig, StringComparison.Ordinal) || (autoRepair && switchEvent is not null))
            {
                await RestartQuickShareAsync();
                actions.Add(new("Android · Quick Share", $"Rebound discovery to {currentRoute.TransportKind}"));
            }
        }

        if (autoRepair && !Settings.QuickShareEnabled && Settings.AirDropEnabled && IsAirDropHardwareSupported)
        {
            if (!ServiceConnected)
            {
                Service.ReconnectNow();
                Service.RequestStatus();
                actions.Add(new("Apple · AirDrop", "Reconnected background AirDrop service"));
            }
            else if (RadioOn)
            {
                int nowAwdl = await Task.Run(AirDropEngine.GetAwdlInterfaceIndex);
                if (!AirDrop.Running || (nowAwdl >= 0 && _awdlIndex >= 0 && nowAwdl != _awdlIndex))
                {
                    await RestartAirDropAsync();
                    actions.Add(new("Apple · AirDrop", "Repaired virtual AirDrop adapter without restart"));
                }
            }
        }

        if (switchEvent is not null && autoRepair && !_isUiSelfTest &&
            (DateTime.UtcNow - _lastNetworkDialogUtc) > TimeSpan.FromSeconds(2))
        {
            _lastNetworkDialogUtc = DateTime.UtcNow;
            ShowNetworkSwitchDialog(switchEvent, currentRoute.TransportKind, actions);
        }
    }

    void ShowNetworkSwitchDialog(NetworkSwitchEvent switchEvent, string transportKind, IReadOnlyList<NetworkRepairItem> actions)
    {
        if (_isExiting) return;
        try
        {
            _networkSwitchDialog ??= new NetworkSwitchDialog();
            if (!_networkSwitchDialog.IsLoaded)
            {
                _networkSwitchDialog.Closed += (_, _) => _networkSwitchDialog = null;
            }
            _networkSwitchDialog.UpdateSwitch(switchEvent, transportKind, actions);
            if (!_networkSwitchDialog.IsVisible)
                _networkSwitchDialog.Show();
        }
        catch (Exception ex)
        {
            AppLogger.Write("net-dialog", $"Failed to display network switch dialog: {ex.Message}");
        }
    }

    async Task RunWatchdogAsync()
    {
        WifiCoordinator.StartRadioMonitor();
        _ = WifiCoordinator.RefreshWindowsWifiAsync();
        await ReconcileLanServicesAsync(forceMdnsRejoin: false);
        SyncDynamicIsland();
        if (Settings.QuickShareEnabled) return;
        if (!IsAirDropHardwareSupported || !Settings.AirDropEnabled || !RadioOn) return;
        // Keep legacy On-Demand AirDrop active while user explicitly keeps AirDrop switched ON
        Service.Touch();
        int now = await Task.Run(AirDropEngine.GetAwdlInterfaceIndex);
        if (now < 0) return;
        if (!AirDrop.Running) await RestartAirDropAsync();
        else if (_awdlIndex < 0) _awdlIndex = now;
        else if (now != _awdlIndex) await RestartAirDropAsync();
    }

    public void TriggerNearbyScan(bool forceWake = false)
    {
        Plugins.SendLookAll(true);
        if (Settings.QuickShareEnabled)
        {
            if (QuickShare.Running)
            {
                QuickShare.Look(true);
                if (forceWake) QuickShare.Rescan();
            }
            else
            {
                _ = RestartQuickShareAsync();
            }
            return;
        }
        if (!IsAirDropHardwareSupported || !Settings.AirDropEnabled) return;
        Service.SetPanelVisible(true);
        if (RadioOn)
            Service.Touch();
        if (RadioState == "starting")
        {
            // Radio is already starting up — don't spam conflicting wake/restart commands.
            return;
        }
        if (forceWake && !RadioOn)
        {
            _wakeAirDropOnReady = true;
            _ = ActivateAirDropWithWakeAsync();
            return;
        }
        if (forceWake && AirDrop.Running)
            AirDrop.Rescan();
        if (AirDrop.Running) AirDrop.Look(true);
        else if (RadioOn) _ = RestartAirDropAsync();
    }

    async Task ActivateAirDropWithWakeAsync()
    {
        try
        {
            await WifiCoordinator.SyncCredentialsToServiceAsync();
            if (!RadioOn && RadioState != "starting")
                Service.Wake(retry: true);
        }
        catch { }
    }

    public bool SendFilesToPeer(string peerId, string[] files)
    {
        if (files.Length == 0) return false;
        var peer = Peers.FirstOrDefault(p => p.Id == peerId);
        if (peer is { Busy: true }) return false;
        if (peerId.StartsWith("plg:", StringComparison.Ordinal))
        {
            var rest = peerId["plg:".Length..];
            int sep = rest.IndexOf(':');
            if (sep > 0)
            {
                var pluginId = rest[..sep];
                var rawPeerId = rest[(sep + 1)..];
                var plgTx = Plugins.SendFiles(pluginId, rawPeerId, files.ToArray());
                if (!string.IsNullOrEmpty(plgTx))
                {
                    var peerNamePlg = peer?.Name ?? "Device";
                    var filesPlg = files.ToArray();
                    var sumPlg = AirDropTransferHelper.SummarizeItems(filesPlg);
                    _sendJobs[plgTx] = new SendJob(plgTx, peerId, peerNamePlg, filesPlg, peer?.Protocol ?? "plugin");
                    if (peer is not null)
                    {
                        peer.Busy = true;
                        peer.Progress = 0;
                        peer.Status = "Sending...";
                    }
                    SetIslandSendState(true, $"Sending {sumPlg} to {peerNamePlg}...", sumPlg, 0, true);
                    return true;
                }
                return false;
            }
        }
        bool isQs = peer?.IsQuickShare == true || peerId.StartsWith("qs:", StringComparison.Ordinal);
        var protocol = isQs ? "quickshare" : "airdrop";
        var txId = Guid.NewGuid().ToString("N")[..8];
        var peerName = peer?.Name ?? "Mobile user";
        var filesCopy = files.ToArray();
        var summary = AirDropTransferHelper.SummarizeItems(filesCopy);
        var countLabel = filesCopy.Length > 1 ? $"{filesCopy.Length} files" : summary;

        _sendJobs[txId] = new SendJob(txId, peerId, peerName, filesCopy, protocol);
        if (peer is not null)
        {
            peer.Busy = true;
            peer.Progress = 0;
            peer.Status = "Preparing...";
        }
        SetIslandSendState(true, $"Sending {countLabel} to {peerName}...", $"Preparing {summary}", 0, true);
        if (isQs)
        {
            if (!QuickShare.SendFiles(txId, peerId, filesCopy))
            {
                _sendJobs.Remove(txId);
                if (peer is not null)
                {
                    peer.Busy = false;
                    peer.SetStickyStatus("Failed to start", TimeSpan.FromSeconds(5));
                }
                SetIslandSendState(false, "", "", 0, false);
                AppLogger.Write("quickshare", "Failed to enqueue send");
            }
            return true;
        }
        if (filesCopy.Any(AirDropMediaHelper.IsImage))
        {
            _ = SendAirDropFilesWithIconAsync(txId, peerId, peerName, summary, filesCopy);
            return true;
        }
        DispatchAirDropSend(txId, peerId, peerName, summary, filesCopy, fileIcon: null);
        return true;
    }

    async Task SendAirDropFilesWithIconAsync(string txId, string peerId, string peerName, string summary, string[] filesCopy)
    {
        byte[]? icon = null;
        try
        {
            icon = await Task.Run(() => AirDropMediaHelper.TryBuildAirDropFileIcon(filesCopy));
        }
        catch { }
        if (_isExiting || !_sendJobs.ContainsKey(txId))
            return;
        DispatchAirDropSend(txId, peerId, peerName, summary, filesCopy, icon);
    }

    void DispatchAirDropSend(string txId, string peerId, string peerName, string summary, string[] filesCopy, byte[]? fileIcon)
    {
        if (!AirDrop.SendFiles(txId, peerId, filesCopy, fileIcon))
        {
            _sendJobs.Remove(txId);
            if (Peers.FirstOrDefault(p => p.Id == peerId) is { } peer)
            {
                peer.Busy = false;
                peer.SetStickyStatus("Failed to start", TimeSpan.FromSeconds(5));
            }
            SetIslandSendState(false, "", "", 0, false);
            AppLogger.Write("airdrop", "Failed to enqueue send");
        }
    }

    void NotifySentCompleted(string peerName, string[] files, string protocol = "airdrop")
    {
        try
        {
            var (title, body) = AirDropTransferHelper.FormatSendCompletedNotification(peerName, files, protocol);
            _lastBalloonTab = "nearby";
            _tray?.ShowBalloonTip(5000, title, body, Forms.ToolTipIcon.Info);
            System.Media.SystemSounds.Asterisk.Play();
        }
        catch { }
    }

    void NotifyIncomingFile(string sender, string summary, long? totalBytes, bool autoAccept, string protocol = "airdrop", string? pin = null)
    {
        try
        {
            var (title, body) = AirDropTransferHelper.FormatIncomingNotification(sender, summary, totalBytes, autoAccept, protocol, pin);
            _lastBalloonTab = "nearby";
            _tray?.ShowBalloonTip(7000, title, body, Forms.ToolTipIcon.Info);
            if (!autoAccept)
                AirDropSoundPlayer.PlayIncomingOfferTone();
        }
        catch { }
    }

    void PromptRetryDeclinedSend(SendJob? job, string title, string prompt)
    {
        try
        {
            var firstLine = prompt.Split('\n')[0];
            _tray?.ShowBalloonTip(5000, title, firstLine, Forms.ToolTipIcon.Warning);
            System.Media.SystemSounds.Exclamation.Play();
        }
        catch { }

        _dynamicIsland?.ExpandHub(IslandHubTab.Drop);
        var result = MessageBox.Show(prompt, $"AiroNotch · {title}", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (result == MessageBoxResult.Yes && job is not null)
        {
            TriggerNearbyScan();
            SendFilesToPeer(job.PeerId, job.Files);
        }
    }

    public void AnswerOffer(string id, bool accept)
    {
        var offer = Offers.FirstOrDefault(x => x.Id == id);
        if (id.StartsWith("plg:", StringComparison.Ordinal))
        {
            var rest = id["plg:".Length..];
            int sep = rest.IndexOf(':');
            if (sep > 0) Plugins.AnswerOffer(rest[..sep], rest[(sep + 1)..], accept);
        }
        else if (offer?.IsQuickShare == true || id.StartsWith("qr:", StringComparison.Ordinal))
            QuickShare.Answer(id, accept);
        else
            AirDrop.Answer(id, accept);
        if (!accept && offer is not null) Offers.Remove(offer);
        else if (offer is not null)
        {
            offer.IsPendingDecision = false;
            offer.Status = "Accepting...";
        }
        SyncDynamicIsland();
    }

    public void DismissOffer(string id)
    {
        if (Offers.FirstOrDefault(x => x.Id == id) is { } off && (off.IsCompleted || (!off.IsPendingDecision && !off.IsActive)))
            Offers.Remove(off);
    }

    public void ClearCompletedOffers()
    {
        foreach (var done in Offers.Where(o => o.IsCompleted || (!o.IsPendingDecision && !o.IsActive)).ToList())
            Offers.Remove(done);
    }

    public void ShowCastWindow(string? url = null, string? deviceName = null, bool mirroring = false)
    {
        if (!Settings.ChromecastEnabled)
            SetChromecastEnabledWithCoupling(true);

        if (_castWindow is null)
        {
            var w = new AirPlayWindow(() => Chromecast.EndSession(), isChromecast: true);
            w.Title = "AiroNotch Cast";
            w.Closed += (_, _) => { if (_castWindow == w) _castWindow = null; };
            _castWindow = w;
        }
        var target = url ?? Chromecast.ViewerUrl;
        if (!string.IsNullOrWhiteSpace(target)) _castWindow.LoadUrl(target);
        _castWindow.SetSession(string.IsNullOrWhiteSpace(deviceName) ? "Chromecast" : $"Cast · {deviceName}", mirroring);
        if (!_castWindow.IsVisible)
        {
            _castWindow.Show();
            if (_castWindow.WindowState == WindowState.Minimized) _castWindow.WindowState = WindowState.Normal;
            _castWindow.Topmost = true;
            _castWindow.Activate();
            _castWindow.Topmost = false;
        }
        else if (_castWindow.WindowState == WindowState.Minimized)
        {
            _castWindow.WindowState = WindowState.Normal;
        }
    }

    public void ShowAirPlayWindow(string? url = null, string? deviceName = null, bool mirroring = true)
    {
        if (!Settings.AirPlayEnabled)
            SetAirPlayEnabledWithCoupling(true);
        if (_airPlayWindow is null)
        {
            var w = new AirPlayWindow(() => AirPlay.EndSession());
            w.Closed += (_, _) => { if (_airPlayWindow == w) _airPlayWindow = null; };
            _airPlayWindow = w;
        }
        var target = url ?? AirPlay.ViewerUrl;
        if (!string.IsNullOrWhiteSpace(target)) _airPlayWindow.LoadUrl(target);
        if (!string.IsNullOrWhiteSpace(deviceName)) _airPlayWindow.SetSession(deviceName, mirroring);
        _airPlayWindow.Show();
        if (_airPlayWindow.WindowState == WindowState.Minimized) _airPlayWindow.WindowState = WindowState.Normal;
        _airPlayWindow.Topmost = true;
        _airPlayWindow.Activate();
        _airPlayWindow.Topmost = false;
    }

    void InitTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Expand Dynamic Island", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (!Settings.DynamicIslandEnabled)
            {
                Settings.DynamicIslandEnabled = true;
                SettingsStore.Save(Settings);
                ApplyDynamicIslandSettings();
            }
            _dynamicIsland?.ExpandHub();
        }));
        menu.Items.Add("Open AirPlay Window", null, (_, _) => Dispatcher.Invoke(() => ShowAirPlayWindow()));
        _islandTrayItem = new Forms.ToolStripMenuItem(Settings.DynamicIslandEnabled ? "Hide Dynamic Island" : "Show Dynamic Island");
        _islandTrayItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            Settings.DynamicIslandEnabled = !Settings.DynamicIslandEnabled;
            SettingsStore.Save(Settings);
            ApplyDynamicIslandSettings();
        });
        menu.Items.Add(_islandTrayItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Dispatcher.Invoke(QuitCleanly));

        System.Drawing.Icon? trayIcon = null;
        try
        {
            if (GetResourceStream(new Uri("pack://application:,,,/Assets/aironotch.ico"))?.Stream is { } iconStream)
                trayIcon = new System.Drawing.Icon(iconStream);
        }
        catch { }
        trayIcon ??= (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath)
            ? System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath)
            : null) ?? System.Drawing.SystemIcons.Application;

        _tray = new Forms.NotifyIcon
        {
            Text = "AiroNotch",
            Icon = trayIcon,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(() =>
        {
            if (!Settings.DynamicIslandEnabled)
            {
                Settings.DynamicIslandEnabled = true;
                SettingsStore.Save(Settings);
                ApplyDynamicIslandSettings();
            }
            _dynamicIsland?.ExpandHub();
        });
        _tray.BalloonTipClicked += (_, _) => Dispatcher.Invoke(() =>
        {
            if (!Settings.DynamicIslandEnabled)
            {
                Settings.DynamicIslandEnabled = true;
                SettingsStore.Save(Settings);
                ApplyDynamicIslandSettings();
            }
            _dynamicIsland?.ExpandHub(_lastBalloonTab == "clipboard" ? IslandHubTab.Clipboard : IslandHubTab.Drop);
        });
    }

    async void QuitCleanly()
    {
        if (_isExiting) return;
        _isExiting = true;
        AppLogger.Write("ui", "QuitCleanly starting");
        AirDropSoundPlayer.StopIncomingCallTune();
        _watchdogTimer?.Stop();
        _mediaTimer?.Stop();
        _sweepTimer?.Stop();
        _netDebounceTimer?.Stop();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _clipWatch?.Stop();
        _internetMonitor.Dispose();
        ClipboardMdns.Dispose();
        ClipboardServer.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        if (_dynamicIsland is not null)
        {
            try { _dynamicIsland.Close(); } catch { }
            _dynamicIsland = null;
        }
        try { _networkSwitchDialog?.Close(); } catch { }
        _networkSwitchDialog = null;
        _airPlayWindow?.CloseOnSessionEnd();
        _castWindow?.CloseOnSessionEnd();
        AirPlay.Dispose();
        Chromecast.Dispose();
        BluetoothHfpClient.CloseActiveSession();
        BluetoothMedia.Dispose();
        AppleAncs.Dispose();
        BluetoothPairing.Dispose();
        BluetoothHub.Dispose();
        Plugins.Dispose();
        await AirDrop.StopAsync();
        await QuickShare.StopAsync();

        bool waitRadioOff = Service.IsConnected &&
            (RadioOn || string.Equals(RadioState, "starting", StringComparison.OrdinalIgnoreCase));
        TaskCompletionSource<bool>? offWaiter = null;
        if (waitRadioOff)
        {
            offWaiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _radioOffWaiter = offWaiter;
        }

        await Service.QuitAsync(TimeSpan.FromSeconds(8));
        if (offWaiter is not null && RadioOn)
        {
            try { await offWaiter.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { }
        }
        _radioOffWaiter = null;

        Service.Dispose();
        var closingSignal = _showSignal;
        _showSignal = null;
        try { closingSignal?.Set(); } catch { }
        closingSignal?.Dispose();
        _singleInstance?.Dispose();
        AppLogger.Write("ui", $"QuitCleanly finished (radioState={RadioState})");
        Shutdown();
    }

    int RunUiSelfTest()
    {
        _isUiSelfTest = true;
        Settings = new AppSettings
        {
            AirPlayEnabled = true,
            AirPlayAutoOpen = true,
            AirPlaySound = true,
            AirPlayMusic = true,
            ThemeMode = "Dark",
        };
        SettingsStore.Normalize(Settings);
        ApplyTheme();

        var tempClipDir = Path.Combine(Path.GetTempPath(), $"asp_uiselftest_{Environment.ProcessId}");
        ClipboardHistory = new ClipboardHistoryStore(Path.Combine(tempClipDir, "history.json"), Path.Combine(tempClipDir, "cache"));
        ClipboardHistory.AddText("iPhone", "https://github.com/asepsayyad007/AiroNotch");
        RefreshClipboardCollection();
        WifiCompatibility = Core.WifiCompatibility.Evaluate([]);
        if (!Settings.AirPlayAutoOpen || !Settings.AirPlaySound || !Settings.AirPlayMusic)
        {
            Console.Error.WriteLine("FAIL: Default AirPlay flags mutated during test init");
            return 1;
        }
        WifiCompatibility = Core.WifiCompatibility.Evaluate([new RawPnpDevice(@"PCI\VEN_17CB&DEV_1107\4&1", "Qualcomm WCN7850")]);
        WifiCompatibility = Core.WifiCompatibility.Evaluate([new RawPnpDevice(@"PCI\VEN_8086&DEV_7A70\3&1", "Killer(R) Wi-Fi 6E AX1650i")]);
        var testPeer = PeerRosterLogic.Upsert(Peers, "test-peer-1", "Test iPhone", "iPhone16,2");
        testPeer.Busy = true;
        testPeer.Progress = 0;
        if (testPeer.ShowProgress || !testPeer.IsWaitingResponse)
        {
            Console.Error.WriteLine("FAIL: Waiting peer should hide 0% progress badge");
            return 1;
        }
        testPeer.Progress = 55;
        if (!testPeer.ShowProgress || testPeer.IsWaitingResponse)
        {
            Console.Error.WriteLine("FAIL: Active transferring peer should show progress badge >= 1%");
            return 1;
        }
        testPeer.Busy = false;
        testPeer.MarkLeaving();
        PeerRosterLogic.SweepStale(Peers, TimeSpan.Zero);
        Offers.Add(new TransferOffer
        {
            Id = "testoffer1",
            Sender = "Test iPhone",
            Summary = "IMG_0824.HEIC",
            IsPendingDecision = false,
            IsActive = false,
            IsCompleted = true,
            SavedFolder = tempClipDir,
            Status = "Saved",
        });
        ClearCompletedOffers();
        Settings.ThemeMode = "Light";
        ApplyTheme();

        foreach (BrandIconKind kind in Enum.GetValues<BrandIconKind>())
        {
            var probe = new BrandIcon { Kind = kind, Width = 16, Height = 16 };
            probe.Measure(new Size(16, 16));
        }

        var ap = new AirPlayWindow { ShowInTaskbar = false, Left = -32000, Top = -32000 };
        ap.Show();
        ap.FitVideoSize(1170, 2532);
        ap.CloseOnSessionEnd();
        var castWin = new AirPlayWindow(isChromecast: true) { ShowInTaskbar = false, Left = -32000, Top = -32000 };
        castWin.Show();
        castWin.CloseOnSessionEnd();

        var island = new DynamicIslandWindow(BuildIslandCallbacks(), headlessTest: true);
        island.Show();
        island.ApplyTheme(dark: true);
        Settings.ActiveNearbyService = "quickshare";
        island.UpdateSnapshot(BuildIslandSnapshot());
        Settings.ActiveNearbyService = "airdrop";
        island.UpdateSnapshot(BuildIslandSnapshot());
        island.ShowDeviceFound("Test iPhone");
        island.ShowDeviceFound("Pixel 9", "quickshare");
        island.ShowClipboardNotice(new IslandClipboardItem("iPhone", "Link", "Example", "https://example.com", "https://example.com", true));
        island.ShowClipboardNotice(new IslandClipboardItem("PC", "Text", "Sent snippet", "Sent snippet", null, false, IsOutgoing: true));
        island.ShowCompactClipboardNotice("Clipboard : Copied (Text)", isOutgoing: false);
        if (!island.IsCompactBannerGlyphVisible)
        {
            Console.Error.WriteLine("FAIL: Compact clipboard notice expected visible clipboard banner glyph");
            return 1;
        }
        island.ExpireCompactServiceBannerForTest();

        island.SetModeForTest(IslandDisplayMode.Compact);
        island.UpdateSnapshot(BuildIslandSnapshot() with
        {
            Bluetooth = new IslandBluetoothSnapshot(
                false, "1 connected",
                [new IslandBluetoothDeviceItem("p1", "Test iPhone", "Phone", true, true, null, IsBatteryPending: true)]),
        });
        if (!island.IsCompactBatteryLoadingVisible || island.IsCompactBatteryTextVisible)
        {
            Console.Error.WriteLine("FAIL: Pending phone battery should show loading bar instead of % text");
            return 1;
        }
        island.UpdateSnapshot(BuildIslandSnapshot() with
        {
            Bluetooth = new IslandBluetoothSnapshot(
                false, "1 connected",
                [new IslandBluetoothDeviceItem("p1", "Test iPhone", "Phone", true, true, 43, IsBatteryPending: false)]),
        });
        if (island.IsCompactBatteryLoadingVisible || !island.IsCompactBatteryTextVisible)
        {
            Console.Error.WriteLine("FAIL: Verified phone battery should replace loading bar with % text");
            return 1;
        }

        var switchDlg = new NetworkSwitchDialog { ShowInTaskbar = false, Left = -32000, Top = -32000 };
        switchDlg.UpdateSwitch(
            new NetworkSwitchEvent("Switched from Wi-Fi to Ethernet", "Switched live without restart.", "Wi-Fi (Home-5G) · 192.168.1.24", "Ethernet · 192.168.1.88"),
            "Ethernet",
            [new NetworkRepairItem("Clipboard Sync", "Rebound to 192.168.1.88"), new NetworkRepairItem("Apple · AirPlay", "Reannounced on 192.168.1.88")]);
        switchDlg.Show();
        switchDlg.UpdateLayout();
        switchDlg.Close();
        island.SetModeForTest(IslandDisplayMode.IncomingOffer);
        island.UpdateLayout();
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateLayout();

        var sampleWithWifi = BuildIslandSnapshot() with
        {
            Wifi = new IslandWifiSnapshot(
                Radio: "on",
                Mode: "concurrent",
                EffectiveMode: "concurrent",
                ConcurrentFallback: "",
                StationRetained: true,
                Ssid: "Home-5G",
                WifiStatus: "connected",
                SecurityText: "WPA2/WPA3",
                IpAddress: "192.168.1.42",
                Gateway: "192.168.1.1",
                Scanning: false,
                WifiError: "",
                CardCannotKeepWifi: false,
                Networks:
                [
                    new IslandWifiNetworkItem("Home-5G", -48, "\uE701", "wpa2/3-psk", "WPA2/WPA3", false, true, true, true),
                    new IslandWifiNetworkItem("Office-5G", -62, "\uE874", "wpa2-psk", "WPA2", false, false, false, false),
                    new IslandWifiNetworkItem("Cafe-Free", -74, "\uE873", "open", "Open", true, false, false, false),
                ],
                KnownNetworks:
                [
                    new IslandKnownNetworkItem("Home-5G", true, false, true),
                    new IslandKnownNetworkItem("Lab-Hidden", false, true, false),
                ]),
            ContactsOnlyCount = 1,
            ChromecastRunning = true,
            ChromecastActiveDevice = "",
            ActiveMedia = new IslandMediaInfo(true, "Midnight City", "Spotify"),
            Toolbox = new IslandToolboxSnapshot(
                AutoAccept: true,
                OriginalMedia: true,
                AirPlayEnabled: true,
                SaveFolder: tempClipDir,
                NeedsServiceInstall: false,
                NeedsServiceRepair: false,
                LatestClipboard: new IslandClipboardItem("iPhone", "Link", "https://example.com", "https://example.com", "https://example.com", true),
                ChromecastEnabled: true,
                ChromecastRunning: true,
                ChromecastCompanionUrl: "http://192.168.1.42:8008/cast?sender=1",
                Capabilities:
                [
                    new IslandCapabilityBadge("airdrop", "Apple · AirDrop", "Supported", true, false, "Wi-Fi AWDL ready"),
                    new IslandCapabilityBadge("quickshare", "Android · Nearby Share", "Ready", true, false, "LAN + BT ready"),
                    new IslandCapabilityBadge("airplay", "Apple · AirPlay", "Ready", true, false, "Screen Mirroring ready"),
                    new IslandCapabilityBadge("chromecast", "Android · Chromecast", "Ready (In Nearby Mode)", true, false, "CastV2 ready"),
                ],
                ShowCapabilityBanner: true),
        };
        island.UpdateSnapshot(sampleWithWifi with { ContactsOnlyCount = 0 });
        island.ExpireCompactServiceBannerForTest();
        island.SetModeForTest(IslandDisplayMode.Compact);
        double mediaCompactWidth = island.CurrentNotchWidth;
        if (!island.IsCompactMediaButtonVisible || island.IsCompactTitleVisible || mediaCompactWidth < 120 || mediaCompactWidth > 205)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow compact music-icon-only indicator failed (visible={island.IsCompactMediaButtonVisible}, titleVisible={island.IsCompactTitleVisible}, width={mediaCompactWidth})");
            return 1;
        }
        island.CompactMediaBtn_Click(island, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if (island.CurrentMode != IslandDisplayMode.Expanded)
        {
            Console.Error.WriteLine($"FAIL: Clicking compact music icon expected Expanded Music tab, got {island.CurrentMode}");
            return 1;
        }
        island.CollapseHub();
        island.UpdateSnapshot(sampleWithWifi);
        island.ExpireCompactServiceBannerForTest();
        island.UpdateSnapshot(sampleWithWifi with { ActiveMedia = null, ChromecastActiveDevice = "", AirPlayActiveDevice = "", ContactsOnlyCount = 0, RadioOn = false, AirDropEnabled = false, AirPlayRunning = false, ChromecastRunning = false, IsActiveServiceEnabled = false, Toolbox = sampleWithWifi.Toolbox! with { AirPlayEnabled = false, ChromecastEnabled = false, ChromecastRunning = false } });
        island.ExpireCompactServiceBannerForTest();
        island.UpdateSnapshot(sampleWithWifi with { ActiveMedia = null, ChromecastActiveDevice = "", AirPlayActiveDevice = "", ContactsOnlyCount = 0, RadioOn = true, AirDropEnabled = true, AirPlayRunning = false, ChromecastRunning = false, IsActiveServiceEnabled = true, HasInternet = false, Toolbox = sampleWithWifi.Toolbox! with { AirPlayEnabled = false, ChromecastEnabled = false, ChromecastRunning = false } });
        island.SetModeForTest(IslandDisplayMode.Compact);
        double airDropOnBannerWidth = island.CurrentNotchWidth;
        if (!island.IsCompactTitleVisible || island.CompactTitleLabel != "AirDrop : ON" || island.CompactPrimaryBrand != BrandIconKind.AirDrop ||
            !island.CompactRightLabel.Contains("M", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow AirDrop-ON banner expected visible 'AirDrop : ON' + AirDrop SVG + AM/PM clock (visible={island.IsCompactTitleVisible}, title='{island.CompactTitleLabel}', brand={island.CompactPrimaryBrand}, right='{island.CompactRightLabel}')");
            return 1;
        }
        island.ExpireCompactServiceBannerForTest();
        island.SetModeForTest(IslandDisplayMode.Compact);
        double airDropSettledWidth = island.CurrentNotchWidth;
        if (island.IsCompactTitleVisible || airDropSettledWidth >= airDropOnBannerWidth || airDropSettledWidth > 180 || island.CompactPrimaryBrand != BrandIconKind.AirDrop)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow settled AirDrop expected tight compact SVG width < {airDropOnBannerWidth} (got {airDropSettledWidth}, titleVisible={island.IsCompactTitleVisible})");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with { ActiveMedia = null, ActiveNearbyService = "quickshare", AirDropEnabled = false, RadioOn = false, QuickShareEnabled = true, QuickShareRunning = true, AirPlayRunning = false, ChromecastRunning = false, IsActiveServiceEnabled = true, ChromecastActiveDevice = "", AirPlayActiveDevice = "", ContactsOnlyCount = 0, Toolbox = sampleWithWifi.Toolbox! with { AirPlayEnabled = false, ChromecastEnabled = false, ChromecastRunning = false } });
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactTitleVisible || island.CompactTitleLabel != "Nearby Share : ON" || island.CompactPrimaryBrand != BrandIconKind.QuickShare)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow QuickShare-ON banner expected 'Nearby Share : ON' + QuickShare SVG (got '{island.CompactTitleLabel}', {island.CompactPrimaryBrand})");
            return 1;
        }
        island.ExpireCompactServiceBannerForTest();
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (island.IsCompactTitleVisible || island.CompactPrimaryBrand != BrandIconKind.QuickShare || island.CurrentNotchWidth > 180)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow settled QuickShare expected tight SVG width (got {island.CurrentNotchWidth}, brand={island.CompactPrimaryBrand})");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with { ActiveMedia = null, ActiveNearbyService = "airdrop", AirDropEnabled = false, RadioOn = false, QuickShareEnabled = false, QuickShareRunning = false, AirPlayRunning = true, ChromecastRunning = false, ChromecastActiveDevice = "", AirPlayActiveDevice = "", ContactsOnlyCount = 0, Toolbox = sampleWithWifi.Toolbox! with { AirPlayEnabled = true, ChromecastEnabled = false, ChromecastRunning = false } });
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactTitleVisible || island.CompactTitleLabel != "AirPlay : ON" || island.CompactPrimaryBrand != BrandIconKind.AirPlay)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow AirPlay-ON banner expected 'AirPlay : ON' + AirPlay SVG (got '{island.CompactTitleLabel}', {island.CompactPrimaryBrand})");
            return 1;
        }
        island.ExpireCompactServiceBannerForTest();
        island.UpdateSnapshot(sampleWithWifi with { ActiveMedia = null, ActiveNearbyService = "quickshare", AirDropEnabled = false, RadioOn = false, QuickShareEnabled = false, QuickShareRunning = false, AirPlayRunning = false, ChromecastRunning = true, ChromecastActiveDevice = "", AirPlayActiveDevice = "", ContactsOnlyCount = 0, Toolbox = sampleWithWifi.Toolbox! with { AirPlayEnabled = false, ChromecastEnabled = true, ChromecastRunning = true } });
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactTitleVisible || island.CompactTitleLabel != "Chromecast : ON" || island.CompactPrimaryBrand != BrandIconKind.Chromecast)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow Chromecast-ON banner expected 'Chromecast : ON' + Chromecast SVG (got '{island.CompactTitleLabel}', {island.CompactPrimaryBrand})");
            return 1;
        }
        island.ExpireCompactServiceBannerForTest();
        island.UpdateSnapshot(sampleWithWifi with { ActiveMedia = null, ChromecastActiveDevice = "", AirPlayActiveDevice = "", ContactsOnlyCount = 0, RadioOn = false, AirDropEnabled = false, QuickShareEnabled = false, QuickShareRunning = false, AirPlayRunning = false, ChromecastRunning = false, HasInternet = true, Toolbox = sampleWithWifi.Toolbox! with { AirPlayEnabled = false, ChromecastEnabled = false, ChromecastRunning = false } });
        island.ExpireCompactServiceBannerForTest();
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (island.CurrentNotchWidth > 180 ||
            !island.CompactRightLabel.Contains("M", StringComparison.Ordinal) ||
            !island.CompactRightLabel.Contains(':'))
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow settled idle expected tight width & AM/PM clock (got width={island.CurrentNotchWidth}, right='{island.CompactRightLabel}')");
            return 1;
        }
        island.ShowBluetoothConnecting("Asep's iPhone");
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactTitleVisible || !island.CompactTitleLabel.Contains("Connecting", StringComparison.Ordinal) ||
            !island.CompactTitleLabel.Contains("Asep's iPhone", StringComparison.Ordinal) || island.IsCompactRetryVisible)
        {
            Console.Error.WriteLine($"FAIL: Relaxed island connecting banner mismatch ('{island.CompactTitleLabel}', retryVisible={island.IsCompactRetryVisible})");
            return 1;
        }
        island.ExpireCompactServiceBannerForTest();
        if (!island.IsCompactTitleVisible || !island.CompactTitleLabel.Contains("Offline", StringComparison.Ordinal) || !island.IsCompactRetryVisible)
        {
            Console.Error.WriteLine($"FAIL: Expired connecting notice must transition to Offline + Retry instead of vanishing (title='{island.CompactTitleLabel}', retryVisible={island.IsCompactRetryVisible})");
            return 1;
        }
        island.ShowBluetoothConnectionNotice("Asep's iPhone", connected: false, allowRetry: true);
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactTitleVisible || !island.CompactTitleLabel.Contains("Disconnected", StringComparison.Ordinal) || !island.IsCompactRetryVisible)
        {
            Console.Error.WriteLine($"FAIL: Relaxed island disconnect + Retry pill mismatch ('{island.CompactTitleLabel}', retryVisible={island.IsCompactRetryVisible})");
            return 1;
        }
        island.ShowBluetoothConnectionNotice("Asep's iPhone", connected: true);
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactTitleVisible || !island.CompactTitleLabel.Contains("Connected", StringComparison.Ordinal) || island.IsCompactRetryVisible)
        {
            Console.Error.WriteLine($"FAIL: Relaxed island connected banner mismatch ('{island.CompactTitleLabel}', retryVisible={island.IsCompactRetryVisible})");
            return 1;
        }
        island.ExpireCompactServiceBannerForTest();
        island.UpdateSnapshot(sampleWithWifi with { ActiveMedia = null, ChromecastActiveDevice = "Pixel 9", ContactsOnlyCount = 1 });
        island.SetModeForTest(IslandDisplayMode.Expanded);
        foreach (var theme in IslandThemes.All)
        {
            island.ApplyIslandTheme(theme.Id);
            island.UpdateLayout();
        }
        island.ApplyIslandTheme("Obsidian");
        island.SelectHubTab(IslandHubTab.Wifi);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        double wifiHeight = island.CurrentNotchHeight;
        island.SelectHubTab(IslandHubTab.Clipboard);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.SelectHubTab(IslandHubTab.Mirror);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        double mirrorHeight = island.CurrentNotchHeight;
        island.SelectHubTab(IslandHubTab.Media);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.SelectHubTab(IslandHubTab.Tools);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.SelectHubTab(IslandHubTab.About);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveOffer = new IslandOfferItem("tx-anim", "iPhone", "Vacation.heic", "Receiving... 64%", 64, false, true, false, ""),
        });
        island.SetModeForTest(IslandDisplayMode.IncomingOffer);
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveOffer = new IslandOfferItem("tx-anim", "iPhone", "Vacation.heic", "Saved", 100, false, false, true, tempClipDir),
        });
        island.SetModeForTest(IslandDisplayMode.IncomingOffer);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        if (wifiHeight <= mirrorHeight)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow tab auto-resize expected Wifi ({wifiHeight}) > Mirror ({mirrorHeight})");
            return 1;
        }
        island.NotifyWifiReply("Office-5G", "password needed");
        island.UpdateLayout();
        island.SelectHubTab(IslandHubTab.Drop);
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveMedia = null,
            ChromecastActiveDevice = "",
            AirPlayActiveDevice = "",
            ContactsOnlyCount = 0,
            RadioOn = true,
            Toolbox = sampleWithWifi.Toolbox! with { ChromecastEnabled = false, ChromecastRunning = false },
        });
        island.ExpireCompactServiceBannerForTest();
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (island.CurrentNotchWidth < 104 || island.CurrentNotchWidth > 180)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow compact idle width expected tight auto-fit (104..180), got {island.CurrentNotchWidth}");
            return 1;
        }
        island.TuckIsland();
        island.UntuckIsland(expandHub: false);
        if (island.CurrentMode != IslandDisplayMode.Compact || island.IsTucked)
        {
            Console.Error.WriteLine($"FAIL: UntuckIsland(false) expected untucked Compact mode, got mode={island.CurrentMode}, tucked={island.IsTucked}");
            return 1;
        }
        island.EvaluateCompactIdleForTest(TimeSpan.FromMinutes(2).TotalMilliseconds is double m2 ? (long)m2 : 120_000);
        if (island.IsIdleFaded || island.IsTucked)
        {
            Console.Error.WriteLine("FAIL: Relaxed island should not fade or hide before 3 minutes idle");
            return 1;
        }
        island.EvaluateCompactIdleForTest((long)TimeSpan.FromMinutes(3).TotalMilliseconds);
        if (!island.IsIdleFaded || island.IsTucked || Math.Abs(island.CompactIslandOpacity - 0.50) > 0.01)
        {
            Console.Error.WriteLine($"FAIL: Relaxed island expected 50% fade after 3m idle (faded={island.IsIdleFaded}, opacity={island.CompactIslandOpacity})");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            Toolbox = sampleWithWifi.Toolbox! with { IslandAutoHide = false },
        });
        island.EvaluateCompactIdleForTest((long)TimeSpan.FromMinutes(10).TotalMilliseconds);
        if (island.IsTucked || !island.IsIdleFaded)
        {
            Console.Error.WriteLine("FAIL: Relaxed island should stay faded without auto-hiding when IslandAutoHide is Off");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            Toolbox = sampleWithWifi.Toolbox! with { IslandAutoHide = true },
        });
        island.EvaluateCompactIdleForTest((long)TimeSpan.FromMinutes(10).TotalMilliseconds);
        if (!island.IsTucked)
        {
            Console.Error.WriteLine("FAIL: Relaxed island should auto-hide after 10m idle when IslandAutoHide is On");
            return 1;
        }
        island.UntuckIsland(expandHub: false);
        if (island.IsTucked || island.IsIdleFaded || Math.Abs(island.CompactIslandOpacity - 1.0) > 0.01)
        {
            Console.Error.WriteLine("FAIL: UntuckIsland expected full 100% opacity and cleared idle fade");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with { ContactsOnlyCount = 0 });
        island.ExpireCompactServiceBannerForTest();
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactMediaButtonVisible || island.IsCompactTitleVisible || island.CurrentNotchWidth < 120 || island.CurrentNotchWidth > 205)
        {
            Console.Error.WriteLine($"FAIL: DynamicIslandWindow compact music icon width out of bounds: {island.CurrentNotchWidth}");
            return 1;
        }
        // Verify independent Internet indicator & Wi-Fi-only AirDrop notice visibility:
        // 1) On Ethernet + AirDrop active with real internet = Green dot & NO Wi-Fi internet-down notice
        island.SelectHubTab(IslandHubTab.Drop);
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveMedia = null, ActiveNearbyService = "airdrop", AirDropEnabled = true, RadioOn = true,
            IsActiveServiceEnabled = true, HasInternet = true, ShowWifiInternetNotice = false,
            Toolbox = sampleWithWifi.Toolbox! with { IsServiceRepairing = false, NeedsServiceInstall = false, NeedsServiceRepair = false },
        });
        island.ExpireCompactServiceBannerForTest();
        if (!island.IsInternetDotGreen || island.IsAirDropNoticeVisible)
        {
            Console.Error.WriteLine($"FAIL: Ethernet + AirDrop active should keep Green internet dot and hide Wi-Fi internet-down notice (green={island.IsInternetDotGreen}, notice={island.IsAirDropNoticeVisible})");
            return 1;
        }
        // 2) On Wi-Fi only (no Ethernet) + AirDrop active & internet paused = Red dot & Wi-Fi internet-down notice visible
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveMedia = null, ActiveNearbyService = "airdrop", AirDropEnabled = true, RadioOn = true,
            IsActiveServiceEnabled = true, HasInternet = false, ShowWifiInternetNotice = true,
            Toolbox = sampleWithWifi.Toolbox! with { IsServiceRepairing = false, NeedsServiceInstall = false, NeedsServiceRepair = false },
        });
        island.ExpireCompactServiceBannerForTest();
        if (island.IsInternetDotGreen || !island.IsAirDropNoticeVisible)
        {
            Console.Error.WriteLine($"FAIL: Wi-Fi-only + AirDrop active with paused internet should show Red dot and notice (green={island.IsInternetDotGreen}, notice={island.IsAirDropNoticeVisible})");
            return 1;
        }

        island.UpdateSnapshot(sampleWithWifi with
        {
            IsActiveServiceEnabled = false,
            Toolbox = sampleWithWifi.Toolbox! with
            {
                ClipboardQrUrl = "http://aironotch-pc.local:47890/?t=test",
                MirrorSwitchWarning = "Apple AirPlay was turned off automatically.",
                NearbySwitchWarning = "Switched to Android · Quick Share.",
                ClipboardEntries =
                [
                    new IslandClipboardEntry("c1", "PC", "Image", "clipboard.png", "PC · Image · 22:01:04 · 33.0 KB", true),
                    new IslandClipboardEntry("c2", "iPhone", "Link", "https://github.com/iptv-org/iptv", "iPhone · Link · 21:46:45 · 32 B", true),
                    new IslandClipboardEntry("c3", "PC", "Text", "Guardrailed video editing MCP server", "PC · Text · 21:46:07 · 36 B", false),
                    new IslandClipboardEntry("c4", "PC", "Link", "https://github.com/KyaniteLabs/kinocut", "PC · Link · 21:45:56 · 38 B", true),
                    new IslandClipboardEntry("c5", "iPhone", "Text", "Short text snippet", "iPhone · Text · 21:44:12 · 18 B", false),
                ],
            },
        });
        island.SelectHubTab(IslandHubTab.Mirror);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateLayout();
        island.SelectHubTab(IslandHubTab.Clipboard);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateLayout();
        island.SelectHubTab(IslandHubTab.Tools);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateLayout();

        island.SelectHubTab(IslandHubTab.Bluetooth);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateLayout();
        if (island.ActiveBtSubTab != "Recents")
        {
            Console.Error.WriteLine($"FAIL: Bluetooth hub tab must default to Recents (got '{island.ActiveBtSubTab}')");
            return 1;
        }

        // Hidden mode incoming call must untuck the island immediately, show PhoneCall mode, and request incoming call tune
        island.TuckIsland();
        if (!island.IsTucked)
        {
            Console.Error.WriteLine("FAIL: DynamicIslandWindow TuckIsland did not enter hidden mode");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveCall = new IslandCallItem("call-1", "Asep", "+15551234567", "Asep's iPhone", "Incoming", false, "00:00"),
        });
        if (island.IsTucked || island.CurrentMode != IslandDisplayMode.PhoneCall || !island.IsIncomingCallTuneRequested)
        {
            Console.Error.WriteLine($"FAIL: Incoming call in hidden mode must untuck into PhoneCall mode and start call tune (tucked={island.IsTucked}, mode={island.CurrentMode}, tune={island.IsIncomingCallTuneRequested})");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveCall = new IslandCallItem("call-1", "Asep", "+15551234567", "Asep's iPhone", "Active", false, "00:03"),
        });
        if (island.IsIncomingCallTuneRequested)
        {
            Console.Error.WriteLine("FAIL: Incoming call tune must stop immediately once call becomes Active");
            return 1;
        }
        // Phone Silent flag must suppress incoming call tune automatically
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveCall = new IslandCallItem("call-2", "Asep", "+15551234567", "Asep's iPhone", "Incoming", false, "00:00", IsSilent: true),
        });
        if (island.IsIncomingCallTuneRequested)
        {
            Console.Error.WriteLine("FAIL: Phone-marked Silent incoming call must suppress PC call tune");
            return 1;
        }
        // User PC call tune mute toggle must suppress non-silent incoming call tune and resume when re-enabled
        island.UpdateSnapshot(sampleWithWifi with
        {
            Toolbox = sampleWithWifi.Toolbox! with { IncomingCallTuneEnabled = false },
            ActiveCall = new IslandCallItem("call-3", "Asep", "+15551234567", "Asep's iPhone", "Incoming", false, "00:00", IsSilent: false),
        });
        if (island.IsIncomingCallTuneEnabled || island.IsIncomingCallTuneRequested)
        {
            Console.Error.WriteLine("FAIL: Muting PC IncomingCallTuneEnabled must suppress incoming call tune");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            Toolbox = sampleWithWifi.Toolbox! with { IncomingCallTuneEnabled = true },
            ActiveCall = new IslandCallItem("call-3", "Asep", "+15551234567", "Asep's iPhone", "Incoming", false, "00:00", IsSilent: false),
        });
        if (!island.IsIncomingCallTuneEnabled || !island.IsIncomingCallTuneRequested)
        {
            Console.Error.WriteLine("FAIL: Re-enabling IncomingCallTuneEnabled must allow incoming call tune");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with { ActiveCall = null });

        // Verify System Wi-Fi On/Off switch + loading spinner animation state propagation
        island.UpdateSnapshot(sampleWithWifi with
        {
            Wifi = sampleWithWifi.Wifi! with { SystemWifiOn = false, WifiStatus = "disconnected", Ssid = "", Networks = [], IsRadioToggling = true },
            Bluetooth = new IslandBluetoothSnapshot(false, "Switching...", [], BluetoothEnabled: true, SystemRadioOn: true, IsRadioToggling: true),
        });
        if (island.IsWifiSystemSwitchOnForTest || island.WifiSsidTextForTest != "System Wi-Fi is Off" || island.IsWifiScanEnabledForTest ||
            !island.IsWifiSwitchLoadingForTest || !island.IsBtSwitchLoadingForTest)
        {
            Console.Error.WriteLine($"FAIL: System Wi-Fi/BT toggle loading state mismatch (switch={island.IsWifiSystemSwitchOnForTest}, ssid='{island.WifiSsidTextForTest}', scan={island.IsWifiScanEnabledForTest}, wifiLoad={island.IsWifiSwitchLoadingForTest}, btLoad={island.IsBtSwitchLoadingForTest})");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            Bluetooth = new IslandBluetoothSnapshot(false, "Ready", [], BluetoothEnabled: true, SystemRadioOn: true, IsRadioToggling: false),
        });
        if (!island.IsWifiSystemSwitchOnForTest || !island.IsWifiScanEnabledForTest || island.IsWifiSwitchLoadingForTest || island.IsBtSwitchLoadingForTest)
        {
            Console.Error.WriteLine("FAIL: System Wi-Fi/BT On & loading clear restore failed");
            return 1;
        }

        // Verify strict App-Only Bluetooth Profile Suite UI blocks Windows-only Leaf Bass Pro and hides Dashboard until an app-approved device connects
        island.SelectHubTab(IslandHubTab.Bluetooth);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateSnapshot(sampleWithWifi with
        {
            Bluetooth = new IslandBluetoothSnapshot(
                IsScanning: false,
                StatusText: "0 approved connected · 1 unapproved Windows device blocked",
                Devices: [],
                StrictProfileOnly: true,
                ApprovedProfiles:
                [
                    new IslandBluetoothApprovedProfileItem(
                        "addr:78A7C7A2A5B0", "Asep's iPhone", "Phone", 0x78A7C7A2A5B0UL,
                        IsConnected: false, BatteryPercent: null, IsCharging: false,
                        AutoConnect: true, AllowCalls: true, AllowMessagesAndContacts: true, AllowNotifications: true, AllowMediaAndBattery: true),
                ],
                BlockedDevices:
                [
                    new IslandBluetoothBlockedItem("win-audio-1", "Leaf Bass Pro", "Audio", 0x112233445566UL, false, "Connected in Windows · Not approved in app"),
                ]),
        });
        island.UpdateLayout();
        if (island.IsBtDashboardVisible || island.BtBlockedCardCount != 1 || island.BtApprovedProfileCount != 1)
        {
            Console.Error.WriteLine($"FAIL: Strict app Bluetooth profile UI mismatch (dash={island.IsBtDashboardVisible}, blocked={island.BtBlockedCardCount}, approved={island.BtApprovedProfileCount})");
            return 1;
        }

        // Verify System Bluetooth Off hides approved/recent device cards & red RadioOffCard cleanly,
        // paired Nearby items show Connect (never Add), connecting rows spin, and Heal spins cleanly.
        island.SelectHubTab(IslandHubTab.Bluetooth);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateSnapshot(sampleWithWifi with
        {
            Bluetooth = new IslandBluetoothSnapshot(
                IsScanning: true,
                StatusText: "Scanning",
                Devices: [],
                NearbyDevices:
                [
                    new IslandBluetoothNearbyItem("bt-1", "Asep's iPhone", "Phone", -41, IsPaired: true, 0x112233445566, IsBle: false),
                ],
                BluetoothEnabled: true,
                SystemRadioOn: true,
                ConnectingDeviceName: "Asep's iPhone",
                IsHealing: true),
        });
        island.UpdateLayout();
        if (!island.IsBtHealVisibleForTest || island.FirstBtNearbyActionForTest != "Connecting…")
        {
            Console.Error.WriteLine($"FAIL: Nearby paired device while connecting mismatch (heal={island.IsBtHealVisibleForTest}, action='{island.FirstBtNearbyActionForTest}')");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            Bluetooth = new IslandBluetoothSnapshot(
                IsScanning: true,
                StatusText: "Scanning",
                Devices: [],
                NearbyDevices:
                [
                    new IslandBluetoothNearbyItem("bt-1", "Asep's iPhone", "Phone", -41, IsPaired: true, 0x112233445566, IsBle: false),
                ],
                BluetoothEnabled: true,
                SystemRadioOn: true,
                ConnectingDeviceName: null,
                IsHealing: false),
        });
        island.UpdateLayout();
        if (island.FirstBtNearbyActionForTest != "Connect")
        {
            Console.Error.WriteLine($"FAIL: Paired nearby device must show 'Connect' instead of 'Add' (got '{island.FirstBtNearbyActionForTest}')");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            Bluetooth = new IslandBluetoothSnapshot(
                IsScanning: false,
                StatusText: "System Bluetooth is Off",
                Devices: [],
                ApprovedProfiles:
                [
                    new IslandBluetoothApprovedProfileItem(
                        "iphone-1", "Asep's iPhone", "Phone", 0x112233445566,
                        IsConnected: false, BatteryPercent: null, IsCharging: false,
                        AutoConnect: true, AllowCalls: true, AllowMessagesAndContacts: true,
                        AllowNotifications: true, AllowMediaAndBattery: true),
                ],
                BluetoothEnabled: true,
                SystemRadioOn: false),
        });
        island.UpdateLayout();
        if (island.IsBtMasterSwitchOnForTest || !island.IsBtScanVisible || island.IsBtRadioOffCardVisible ||
            island.IsBtProfileSuiteVisibleForTest || !island.IsBtOffPlaceholderVisible || island.BtBlockedCardCount != 0)
        {
            Console.Error.WriteLine($"FAIL: System Bluetooth Off UI mismatch (switch={island.IsBtMasterSwitchOnForTest}, scan={island.IsBtScanVisible}, radioOffCard={island.IsBtRadioOffCardVisible}, profSuite={island.IsBtProfileSuiteVisibleForTest}, offCard={island.IsBtOffPlaceholderVisible}, blocked={island.BtBlockedCardCount})");
            return 1;
        }
        island.ShowBluetoothRadioOnNotice();
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactTitleVisible || island.CompactTitleLabel != "Bluetooth · On")
        {
            Console.Error.WriteLine($"FAIL: Relaxed island Bluetooth On notice mismatch (title='{island.CompactTitleLabel}')");
            return 1;
        }
        island.ShowBluetoothSystemOffNotice();
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (!island.IsCompactTitleVisible || island.CompactTitleLabel != "Bluetooth : OFF" ||
            !island.IsCompactRetryVisible || island.CompactActionLabel != "Turn On")
        {
            Console.Error.WriteLine($"FAIL: Relaxed island Bluetooth Off Turn-On notice mismatch (title='{island.CompactTitleLabel}', retry={island.IsCompactRetryVisible}, action='{island.CompactActionLabel}')");
            return 1;
        }
        island.SelectHubTab(IslandHubTab.Bluetooth);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateSnapshot(sampleWithWifi with
        {
            Bluetooth = new IslandBluetoothSnapshot(
                IsScanning: false,
                StatusText: "Bluetooth is Off",
                Devices: [],
                BluetoothEnabled: false,
                SystemRadioOn: true),
        });
        island.UpdateLayout();
        if (island.IsBtScanVisible || !island.IsBtOffPlaceholderVisible || island.IsBtDashboardVisible)
        {
            Console.Error.WriteLine($"FAIL: App Bluetooth Off switch must hide Scan & all info (scan={island.IsBtScanVisible}, offCard={island.IsBtOffPlaceholderVisible}, dash={island.IsBtDashboardVisible})");
            return 1;
        }

        // Verify missed call badge clears when viewing Recents & ringtone tooltip is concise 1 word
        island.SelectHubTab(IslandHubTab.Drop);
        island.SetModeForTest(IslandDisplayMode.Compact);
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveMedia = null,
            ChromecastActiveDevice = "",
            AirPlayActiveDevice = "",
            ContactsOnlyCount = 0,
            Toolbox = sampleWithWifi.Toolbox! with { IncomingCallTuneEnabled = true },
            Bluetooth = new IslandBluetoothSnapshot(
                IsScanning: false,
                StatusText: "Ready",
                Devices: [],
                UnreadMissedCalls: 2),
        });
        island.ExpireCompactServiceBannerForTest();
        island.SetModeForTest(IslandDisplayMode.Compact);
        if (island.CompactMissedCallCount != 2 || island.BtCallTuneTooltip != "Ring")
        {
            Console.Error.WriteLine($"FAIL: Expected compact missed=2 and 'Ring' tooltip (missed={island.CompactMissedCallCount}, tip='{island.BtCallTuneTooltip}')");
            return 1;
        }
        island.SelectHubTab(IslandHubTab.Bluetooth);
        island.SetModeForTest(IslandDisplayMode.Expanded);
        island.UpdateSnapshot(sampleWithWifi with
        {
            Toolbox = sampleWithWifi.Toolbox! with { IncomingCallTuneEnabled = false },
            Bluetooth = new IslandBluetoothSnapshot(
                IsScanning: false,
                StatusText: "Ready",
                Devices: [],
                UnreadMissedCalls: 2),
        });
        if (island.CompactMissedCallCount != 0 || island.IsExpandedMissedBadgeVisible || island.BtCallTuneTooltip != "Silent")
        {
            Console.Error.WriteLine($"FAIL: Expanded Recents must hide missed badge and Silent tooltip must be single word (compact={island.CompactMissedCallCount}, badge={island.IsExpandedMissedBadgeVisible}, tip='{island.BtCallTuneTooltip}')");
            return 1;
        }

        // Verify hidden/tucked island stays tucked on battery % ticks during charging, and 80% alert re-tucks cleanly
        island.SetModeForTest(IslandDisplayMode.Compact);
        island.TuckIsland();
        island.ShowMobileChargingEffect("Asep's iPhone", 74, 4, justStarted: false);
        if (!island.IsTucked)
        {
            Console.Error.WriteLine("FAIL: Hidden island must remain tucked when charging battery percentage ticks up");
            return 1;
        }
        island.ShowBattery80Alert("Asep's iPhone", 80);
        if (island.IsTucked || string.IsNullOrWhiteSpace(island.ActiveCompactBannerLabel) || !island.ActiveCompactBannerLabel.Contains("80% Charged", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"FAIL: 80% charging alert did not surface compact banner (tucked={island.IsTucked}, label='{island.ActiveCompactBannerLabel}')");
            return 1;
        }
        island.ExpireCompactServiceBannerForTest();
        if (!island.IsTucked)
        {
            Console.Error.WriteLine("FAIL: Island must auto-tuck back after 80% alert expires when previously hidden");
            return 1;
        }
        island.UntuckIsland(expandHub: false);

        // Verify Active Call card supports minimize-to-relaxed with CompactCallBadge, restore, ExpandHub, and real-time clock formatting
        var callStart = DateTimeOffset.UtcNow.AddSeconds(-42);
        island.UpdateSnapshot(sampleWithWifi with
        {
            ActiveCall = new IslandCallItem(
                "call-test-1",
                "Sofiyan Shaikh",
                "+919999999999",
                "Asep's iPhone",
                "Active",
                Muted: false,
                DurationText: "00:00",
                StartedAtUtc: callStart,
                AudioOnPc: true,
                AudioRouteNote: "PC (Speaker + Mic)"),
        });
        if (island.CurrentMode != IslandDisplayMode.PhoneCall || !island.CallStatusLabelForTest.Contains("00:42", StringComparison.Ordinal) || !island.CallStatusLabelForTest.Contains("PC Audio", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"FAIL: Active call card expected PhoneCall mode, live 00:42 timer & PC Audio tag (mode={island.CurrentMode}, status='{island.CallStatusLabelForTest}')");
            return 1;
        }
        island.MinimizeCallToCompactForTest();
        if (island.CurrentMode != IslandDisplayMode.Compact || !island.IsCallMinimizedToCompact || !island.IsCompactCallBadgeVisible || !island.CompactCallTimerForTest.Contains("00:4", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"FAIL: Drag-up minimized call expected Compact mode with visible animated call badge (mode={island.CurrentMode}, badge={island.IsCompactCallBadgeVisible}, timer='{island.CompactCallTimerForTest}')");
            return 1;
        }
        island.ExpandHub();
        if (island.CurrentMode != IslandDisplayMode.Expanded)
        {
            Console.Error.WriteLine($"FAIL: Expanding island during active call must enter Expanded mode (mode={island.CurrentMode})");
            return 1;
        }
        island.RestoreCallFromCompactForTest();
        if (island.CurrentMode != IslandDisplayMode.PhoneCall || island.IsCallMinimizedToCompact)
        {
            Console.Error.WriteLine($"FAIL: Clicking CompactCallBadge must restore PhoneCall card (mode={island.CurrentMode})");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with { ActiveCall = null });

        // Verify System Wi-Fi On/Off switch + loading spinner animation state propagation
        island.UpdateSnapshot(sampleWithWifi with
        {
            Wifi = sampleWithWifi.Wifi! with { SystemWifiOn = false, WifiStatus = "disconnected", Ssid = "", Networks = [], IsRadioToggling = true },
            Bluetooth = new IslandBluetoothSnapshot(false, "Switching...", [], BluetoothEnabled: true, SystemRadioOn: true, IsRadioToggling: true),
        });
        if (island.IsWifiSystemSwitchOnForTest || island.WifiSsidTextForTest != "System Wi-Fi is Off" || island.IsWifiScanEnabledForTest ||
            !island.IsWifiSwitchLoadingForTest || !island.IsBtSwitchLoadingForTest)
        {
            Console.Error.WriteLine($"FAIL: System Wi-Fi/BT toggle loading state mismatch (switch={island.IsWifiSystemSwitchOnForTest}, ssid='{island.WifiSsidTextForTest}', scan={island.IsWifiScanEnabledForTest}, wifiLoad={island.IsWifiSwitchLoadingForTest}, btLoad={island.IsBtSwitchLoadingForTest})");
            return 1;
        }
        island.UpdateSnapshot(sampleWithWifi with
        {
            Bluetooth = new IslandBluetoothSnapshot(false, "Ready", [], BluetoothEnabled: true, SystemRadioOn: true, IsRadioToggling: false),
        });
        if (!island.IsWifiSystemSwitchOnForTest || !island.IsWifiScanEnabledForTest || island.IsWifiSwitchLoadingForTest || island.IsBtSwitchLoadingForTest)
        {
            Console.Error.WriteLine("FAIL: System Wi-Fi/BT On & loading clear restore failed");
            return 1;
        }

        if (island.CurrentShapeGeometry is null)
        {
            Console.Error.WriteLine("FAIL: DynamicIslandWindow did not produce notch geometry");
            return 1;
        }
        island.Close();

        AirDropMediaHelper.VerifySelfTest(tempClipDir);
        try { if (Directory.Exists(tempClipDir)) Directory.Delete(tempClipDir, true); } catch { }

        Console.WriteLine("PASS: UI self-test (AirPlayWindow + DynamicIslandWindow + FileIcon preview + Settings intact)");
        return 0;
    }

    void ApplyDynamicIslandSettings()
    {
        if (_islandTrayItem is not null)
            _islandTrayItem.Text = Settings.DynamicIslandEnabled ? "Hide Dynamic Island" : "Show Dynamic Island";
        if (Settings.DynamicIslandEnabled)
        {
            if (_dynamicIsland is null)
            {
                _dynamicIsland = new DynamicIslandWindow(BuildIslandCallbacks());
                _dynamicIsland.ApplyTheme(NativeBackdrop.IsDarkPreferred(Settings.ThemeMode));
                _dynamicIsland.ApplyIslandTheme(Settings.IslandTheme);
                _dynamicIsland.Show();
            }
            else
            {
                _dynamicIsland.ApplyIslandTheme(Settings.IslandTheme);
            }
            SyncDynamicIsland();
        }
        else if (_dynamicIsland is not null)
        {
            try { _dynamicIsland.Close(); } catch { }
            _dynamicIsland = null;
        }
    }

    void SetIslandSendState(bool active, string title, string detail, double progress, bool waiting)
    {
        _islandSendActive = active;
        _islandSendTitle = title;
        _islandSendDetail = detail;
        _islandSendProgress = progress;
        _islandSendWaiting = waiting;
        SyncDynamicIsland();
    }

    void SyncDynamicIsland()
    {
        if (_dynamicIsland is null || _isExiting) return;
        _dynamicIsland.UpdateSnapshot(BuildIslandSnapshot());
    }

    IslandStatusSnapshot BuildIslandSnapshot()
    {
        var peers = Peers.Select(p => new IslandPeerItem(
            p.Id, p.Name, p.Subtitle, p.Busy, p.Progress, p.Status, p.IsWaitingResponse, p.ShowProgress, p.Protocol)).ToList();
        var activeOffer = Offers.FirstOrDefault(o => o.IsPendingDecision || o.IsActive || o.IsCompleted) is { } top
            ? new IslandOfferItem(top.Id, top.Sender, top.Summary, top.Status, top.Progress,
                top.IsPendingDecision, top.IsActive, top.IsCompleted, top.SavedFolder, top.Protocol)
            : null;

        var parsedWifi = WifiCoordinator.BuildEffectiveState();
        var wifiSnap = new IslandWifiSnapshot(
            parsedWifi.Radio,
            parsedWifi.Mode,
            parsedWifi.EffectiveMode,
            parsedWifi.ConcurrentFallback,
            parsedWifi.StationRetained,
            parsedWifi.Ssid,
            parsedWifi.WifiStatus,
            parsedWifi.SecurityText,
            parsedWifi.IpAddress,
            parsedWifi.Gateway,
            parsedWifi.Scanning,
            parsedWifi.WifiError,
            parsedWifi.CardCannotKeepWifi,
            parsedWifi.Networks.Select(n => new IslandWifiNetworkItem(
                n.Ssid, n.Dbm, n.BarsGlyph, n.Security, n.SecurityText, n.Open, n.Saved, n.Auto, n.Connected)).ToList(),
            parsedWifi.KnownNetworks.Select(k => new IslandKnownNetworkItem(
                k.Ssid, k.Auto, k.Hidden, k.Connected)).ToList(),
            SystemWifiOn: WifiCoordinator.SystemWifiRadioOn,
            IsRadioToggling: WifiCoordinator.IsSystemRadioToggling);

        IslandClipboardItem? latestClip = ClipboardHistory.Latest() is { } lc
            ? new IslandClipboardItem(lc.Source, lc.Kind, lc.Title, lc.Title, lc.IsLink ? lc.TextContent : null, lc.IsLink)
            : null;
        var capBadges = (_capabilityReport ?? CapabilityDiagnostics.Evaluate(WifiCompatibility)).All
            .Select(c => new IslandCapabilityBadge(c.Id, c.Name, c.StatusText, c.IsSupported, c.IsLimited, c.Detail))
            .ToList();

        var clipEntries = ClipboardHistory.Snapshot()
            .Select(c => new IslandClipboardEntry(c.Id, c.Source, c.Kind, c.Title, c.Subtitle, c.CanOpen))
            .ToList();
        int clipPort = ClipboardServer.IsRunning ? ClipboardServer.Port : Settings.ClipboardPort;
        string mdnsPortalUrl = ClipboardServer.FormatPortalUrl(Settings, clipPort);
        string clipQrUrl = mdnsPortalUrl;

        var toolboxSnap = new IslandToolboxSnapshot(
            Settings.AirDropAutoAccept,
            Settings.AirDropOriginalMedia,
            Settings.AirPlayEnabled,
            Settings.SaveFolder,
            NeedsServiceInstall: !_isRepairingService && IsAirDropHardwareSupported && !ServiceConnected && !ServiceNeedsRepair && RuntimeLocator.FindServiceExe() is not null,
            NeedsServiceRepair: !_isRepairingService && IsAirDropHardwareSupported && ServiceNeedsRepair,
            LatestClipboard: latestClip,
            IslandTheme: Settings.IslandTheme,
            DiscoveryEveryone: !string.Equals(Settings.AirDropMode, "off", StringComparison.OrdinalIgnoreCase) && Settings.AirDropEnabled,
            ChromecastEnabled: Settings.ChromecastEnabled,
            ChromecastRunning: Chromecast.IsRunning,
            ChromecastCompanionUrl: Chromecast.CompanionSenderUrl ?? "",
            Capabilities: capBadges,
            ShowCapabilityBanner: _showCapabilityBanner,
            ClockUse24Hour: Settings.ClockUse24Hour,
            ClipboardEnabled: Settings.ClipboardEnabled,
            ClipboardPinEnabled: Settings.ClipboardPinEnabled,
            ClipboardPin: Settings.ClipboardPin,
            ClipboardAuthSessions: ClipboardServer.ActiveSessionCount,
            ClipboardAutoCopy: Settings.ClipboardAutoCopy,
            ClipboardAutoOpenLinks: Settings.ClipboardAutoOpenLinks,
            ClipboardEndpointUrl: ClipboardServer.FormatClipUrl(Settings, clipPort),
            ClipboardPortalUrl: ClipboardServer.FormatPortalUrl(Settings, clipPort),
            ClipboardEntries: clipEntries,
            ClipboardQrUrl: clipQrUrl,
            MirrorSwitchWarning: _mirrorSwitchWarning,
            NearbySwitchWarning: _nearbySwitchWarning,
            IsServiceRepairing: _isRepairingService,
            IslandAutoHide: Settings.IslandAutoHide,
            AutoRepairOnNetworkSwitch: Settings.AutoRepairOnNetworkSwitch,
            StartOnWindowsStartup: Settings.StartOnWindowsStartup,
            Plugins: Plugins.ListPlugins().Select(p => new IslandPluginItem(
                p.Id, p.Name, p.Version, p.Author, p.Description, p.Category, p.Brands,
                p.IsBuiltIn, p.Enabled, p.State.ToString(), p.Error, p.PeerCount)).ToList(),
            PluginsFolder: Plugins.UserPluginsDir,
            RepairStatusText: _repairStatusText,
            IncomingCallTuneEnabled: Settings.IncomingCallTuneEnabled);

        bool airdropHoldingCard = !IsQuickShareMode && Settings.AirDropEnabled &&
                                  (RadioOn || string.Equals(RadioState, "starting", StringComparison.OrdinalIgnoreCase));
        var activeRoute = LanNetworkHelper.InspectActiveRoute(WifiCoordinator.CurrentWindowsSsid);
        bool hasEthernet = !string.IsNullOrEmpty(activeRoute.EthernetIp);
        bool hasWifiNow = !string.IsNullOrEmpty(activeRoute.WifiIp) ||
                          string.Equals(parsedWifi.WifiStatus, "connected", StringComparison.OrdinalIgnoreCase);
        if (hasEthernet || (hasWifiNow && !airdropHoldingCard))
            _wifiPausedForAirDrop = false;
        else if (airdropHoldingCard && _hadWifiBeforeAirDrop)
            _wifiPausedForAirDrop = true;
        _hadWifiBeforeAirDrop = !hasEthernet && hasWifiNow;

        bool hasInternet = _internetMonitor.HasInternet;
        bool showWifiInternetNotice = !hasEthernet && (hasWifiNow || (_wifiPausedForAirDrop && airdropHoldingCard && !hasInternet));
        bool activeServiceEnabled = IsQuickShareMode ? Settings.QuickShareEnabled : Settings.AirDropEnabled;
        IslandCallItem? activeCall = BluetoothCalls.CurrentCall is { } curCall
            ? new IslandCallItem(
                curCall.CallId,
                curCall.CallerName,
                curCall.PhoneNumber,
                curCall.DeviceName,
                curCall.State.ToString(),
                curCall.Muted,
                BluetoothCallService.FormatCallDuration(curCall.StartedAtUtc),
                curCall.IsSilent,
                StartedAtUtc: curCall.StartedAtUtc,
                AudioOnPc: BluetoothCalls.AudioOnPc,
                AudioRouteNote: BluetoothCalls.AudioRouteStatus)
            : null;
        bool btFeatureOn = Settings.BluetoothEnabled;
        bool btRadioOn = BluetoothHub.IsSystemRadioOn;
        var btPart = btFeatureOn && btRadioOn
            ? GetApprovedPartition()
            : new BluetoothPartitionResult([], []);
        var startupTarget = btFeatureOn ? BluetoothAccessProfile.SelectStartupTarget(Settings) : null;
        var approvedProfileItems = Settings.ApprovedBluetoothDevices.Select(p =>
        {
            var liveDev = btPart.Permitted.FirstOrDefault(d =>
                BluetoothAccessProfile.Matches(p, d.Name, d.BluetoothAddress, d.Id));
            return new IslandBluetoothApprovedProfileItem(
                BluetoothAccessProfile.GetProfileKey(p),
                p.Name,
                p.Kind,
                p.BluetoothAddress,
                liveDev is not null,
                liveDev?.BatteryPercent,
                liveDev?.IsCharging ?? false,
                p.AutoConnect,
                p.AllowCalls,
                p.AllowMessagesAndContacts,
                p.AllowNotifications,
                p.AllowMediaAndBattery);
        }).ToList();
        var blockedItems = btPart.Denied.Select(d => new IslandBluetoothBlockedItem(
            d.Id,
            d.Name,
            d.Kind,
            d.BluetoothAddress,
            d.Transport.Contains("LE", StringComparison.OrdinalIgnoreCase),
            "Connected in Windows · Not approved in app")).ToList();
        var btStatusSummary = !btFeatureOn
            ? "Bluetooth is Off"
            : !btRadioOn
                ? "System Bluetooth is Off"
                : btPart.Permitted.Count > 0
                    ? $"{btPart.Permitted.Count} app-approved device{(btPart.Permitted.Count == 1 ? "" : "s")} connected" +
                      (blockedItems.Count > 0 ? $" · {blockedItems.Count} Windows blocked" : "")
                    : (blockedItems.Count > 0
                        ? $"0 approved connected · {blockedItems.Count} unapproved Windows device{(blockedItems.Count == 1 ? "" : "s")} blocked"
                        : BluetoothHub.StatusText);

        return new IslandStatusSnapshot(
            Settings.DeviceName,
            IsAirDropHardwareSupported,
            ServiceConnected,
            RadioOn,
            Channel,
            AirPlay.IsRunning,
            AirPlay.ActiveDeviceName ?? "",
            _islandSendActive,
            _islandSendTitle,
            _islandSendDetail,
            _islandSendProgress,
            _islandSendWaiting,
            peers,
            activeOffer,
            Settings.QuickShareEnabled,
            QuickShare.Running,
            Settings.ActiveNearbyService,
            wifiSnap,
            toolboxSnap,
            Settings.IslandTheme,
            ContactsOnlyCount,
            BeaconUnavailable,
            Chromecast.IsRunning,
            Chromecast.ActiveDeviceName ?? "",
            ResolveIslandMediaInfo(),
            IsActiveServiceEnabled: activeServiceEnabled,
            AirDropEnabled: Settings.AirDropEnabled,
            HasInternet: hasInternet,
            ShowWifiInternetNotice: showWifiInternetNotice,
            ActiveCall: btFeatureOn && btRadioOn ? activeCall : null,
            Bluetooth: new IslandBluetoothSnapshot(
                btFeatureOn && btRadioOn && BluetoothHub.IsScanning,
                btStatusSummary,
                btPart.Permitted.Select(d => new IslandBluetoothDeviceItem(
                    d.Id, d.Name, d.Kind, d.SupportsCalls, d.Connected,
                    _startupBatteryReleased ? d.BatteryPercent : null,
                    d.Address, d.Model, d.Manufacturer, d.Transport,
                    _startupBatteryReleased && d.IsCharging,
                    _startupBatteryReleased ? d.ChargeDelta : 0,
                    _startupBatteryReleased && d.BatteryPercent is null && d.IsBatteryPending)).ToList(),
                btFeatureOn && btRadioOn
                    ? BluetoothHub.NearbyDevices
                        .Where(n => !btPart.Permitted.Any(p =>
                            string.Equals(BluetoothAccessProfile.NormalizeKey(p.Name), BluetoothAccessProfile.NormalizeKey(n.Name), StringComparison.Ordinal)))
                        .OrderByDescending(n => string.Equals(n.Kind, "Phone", StringComparison.OrdinalIgnoreCase))
                        .Select(n => new IslandBluetoothNearbyItem(
                            n.Id, n.Name, n.Kind, n.SignalDbm, n.IsPaired, n.BluetoothAddress, n.IsBle)).ToList()
                    : [],
                BluetoothContacts.Contacts.Select(c => new IslandBluetoothContactItem(
                    c.Name, c.Phone, c.Source)).ToList(),
                BluetoothContacts.StatusText,
                BluetoothContacts.SyncFailed,
                _btNotifications.Take(4).ToList(),
                BluetoothMessages.Messages.Select(m =>
                {
                    var resolvedSender = m.IsOutgoing ? m.Sender : BluetoothContacts.ResolveContactName(m.Sender);
                    var resolvedRecipient = BluetoothContacts.ResolveContactName(m.Recipient);
                    return new IslandBluetoothMessageItem(
                        m.Id,
                        string.IsNullOrWhiteSpace(resolvedSender) ? m.Sender : resolvedSender,
                        string.IsNullOrWhiteSpace(resolvedRecipient) ? m.Recipient : resolvedRecipient,
                        m.Body, m.IsOutgoing, m.SourceApp, m.TimestampText, m.IsUnread);
                }).ToList(),
                BluetoothMessages.StatusText,
                BluetoothMessages.PermissionNeeded,
                btFeatureOn && btRadioOn && BluetoothPairing.State is { Stage: not BtPairingStage.Idle } ps
                    ? new IslandBluetoothPairingState(
                        IsVisible: true,
                        ps.Stage.ToString(),
                        ps.DeviceName,
                        ps.Title,
                        ps.Message,
                        ps.Pin,
                        ps.AllowRePair,
                        ps.Stage is BtPairingStage.Pairing or BtPairingStage.Connecting)
                    : null,
                BluetoothContacts.RecentCalls.Select(r => new IslandBluetoothRecentCallItem(
                    r.Name, r.Phone, r.CallType, r.TimestampText)).ToList(),
                BluetoothContacts.RecentsStatusText,
                btFeatureOn && btRadioOn && Volatile.Read(ref _contactsSyncDepth) > 0,
                btFeatureOn && btRadioOn && Volatile.Read(ref _recentsSyncDepth) > 0,
                btFeatureOn && btRadioOn && Volatile.Read(ref _messagesSyncDepth) > 0,
                btFeatureOn && btRadioOn ? BluetoothMessages.UnreadCount : 0,
                btFeatureOn && btRadioOn ? (_unackedMissedUids.Count + _unackedMissedExtra) : 0,
                startupTarget?.Name ?? "",
                btFeatureOn && btRadioOn && _btAutoConnecting,
                Settings.BluetoothAutoConnect,
                startupTarget is not null && btRadioOn,
                Settings.StrictAppBluetoothProfileOnly,
                approvedProfileItems,
                blockedItems,
                btFeatureOn,
                btRadioOn,
                _isTogglingBtRadio,
                _btConnectingProfileKey,
                _btConnectingDeviceName,
                _btFailedProfileKey,
                _btFailedReason,
                _isHealingBluetooth));
    }

    IslandMediaInfo? ResolveIslandMediaInfo()
    {
        var phone = BluetoothMedia.Snapshot;
        bool usePhone = _mediaSourcePref switch
        {
            "pc" => false,
            "phone" => phone.HasPhoneMedia || phone.HasAmsConnection || phone.CanStreamAudioToPc,
            _ => !_latestMedia.IsPlaying && phone.HasPhoneMedia,
        };

        if (usePhone)
        {
            return new IslandMediaInfo(
                IsPlaying: phone.IsPlaying,
                Title: phone.Title,
                AppName: phone.PlayerName,
                SourceKind: "Phone",
                DeviceName: phone.DeviceName,
                Artist: phone.Artist,
                CanStreamAudioToPc: phone.CanStreamAudioToPc,
                IsStreamingAudioToPc: phone.IsStreamingAudioToPc,
                AudioStreamStatus: phone.AudioStatus,
                SelectedSource: _mediaSourcePref);
        }

        if (_latestMedia.IsPlaying || phone.CanStreamAudioToPc || phone.HasPhoneMedia)
        {
            return new IslandMediaInfo(
                IsPlaying: _latestMedia.IsPlaying,
                Title: _latestMedia.IsPlaying ? _latestMedia.Title : "",
                AppName: _latestMedia.IsPlaying ? _latestMedia.AppName : "",
                SourceKind: "PC",
                DeviceName: phone.DeviceName,
                Artist: "",
                CanStreamAudioToPc: phone.CanStreamAudioToPc,
                IsStreamingAudioToPc: phone.IsStreamingAudioToPc,
                AudioStreamStatus: phone.AudioStatus,
                SelectedSource: _mediaSourcePref);
        }
        return null;
    }

    IslandCallbacks BuildIslandCallbacks() => new()
    {
        OpenAirPlayWindow = () => ShowAirPlayWindow(),
        StopAirPlaySession = () => AirPlay.EndSession(),
        ScanNearby = () => TriggerNearbyScan(forceWake: true),
        QuickSendToPeer = peerId =>
        {
            var staged = _stagedDropFiles;
            _stagedDropFiles = null;
            if (staged is { Length: > 0 })
            {
                SendFilesToPeer(peerId, staged);
                return;
            }
            var wasTopmost = _dynamicIsland?.Topmost ?? true;
            if (_dynamicIsland is not null) _dynamicIsland.Topmost = false;
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select files to send",
                    Multiselect = true,
                };
                if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
                    SendFilesToPeer(peerId, dlg.FileNames);
            }
            finally
            {
                if (_dynamicIsland is not null) _dynamicIsland.Topmost = wasTopmost;
            }
        },
        DropFilesOnPeer = (peerId, files) =>
        {
            if (files.Length > 0)
            {
                _stagedDropFiles = null;
                SendFilesToPeer(peerId, files);
            }
        },
        DropFilesToIsland = files =>
        {
            if (files.Length == 0) return;
            var live = Peers.Where(p => !p.Stale && !p.IsLeaving).ToList();
            if (live.Count == 1)
            {
                _stagedDropFiles = null;
                SendFilesToPeer(live[0].Id, files);
                return;
            }
            _stagedDropFiles = files;
            TriggerNearbyScan(forceWake: true);
            _dynamicIsland?.ExpandHub(IslandHubTab.Drop);
        },
        AcceptOffer = id => AnswerOffer(id, accept: true),
        DeclineOffer = id => AnswerOffer(id, accept: false),
        OpenSavedFolder = dir =>
        {
            try
            {
                if (Directory.Exists(dir))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
            }
            catch { }
        },
        DismissOffer = DismissOffer,
        OpenUrl = url =>
        {
            try
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
            }
            catch { }
        },
        SwitchNearbyService = SetActiveNearbyService,
        HideIslandRequested = () =>
        {
            Settings.DynamicIslandEnabled = false;
            SettingsStore.Save(Settings);
            ApplyDynamicIslandSettings();
        },
        OnHubOpened = () =>
        {
            TriggerNearbyScan(forceWake: false);
            if (IsServiceWifiManaged)
            {
                Service.RequestStatus();
                if (!WifiCoordinator.HasCachedNetworks)
                    Service.WifiScan();
            }
            else
            {
                _ = WifiCoordinator.RefreshWindowsWifiAsync(forceScan: !WifiCoordinator.HasCachedNetworks);
            }
        },
        WifiScan = ssid => WifiCoordinator.Scan(ssid),
        WifiConnect = (ssid, pass, autoConnect, hidden) => _ = WifiCoordinator.ConnectAsync(ssid, pass, autoConnect, hidden),
        WifiDisconnect = () => _ = WifiCoordinator.DisconnectAsync(),
        ToggleSystemWifiRadio = on => _ = WifiCoordinator.SetSystemWifiOnAsync(on),
        WifiForget = ssid => _ = WifiCoordinator.ForgetAsync(ssid),
        WifiSetAuto = (ssid, auto) => _ = WifiCoordinator.SetAutoConnectAsync(ssid, auto),
        SetAirDropMode = mode =>
        {
            bool turnOff = string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase);
            Settings.AirDropMode = turnOff ? "off" : "ondemand";
            if (!turnOff)
                EnableNearbyServiceWithCoupling(toQuickShare: false, enabled: true);
            else
            {
                SettingsStore.Save(Settings);
                ApplySettings(syncRadioMode: true);
                SyncDynamicIsland();
            }
        },
        ToggleAutoAccept = enabled =>
        {
            Settings.AirDropAutoAccept = enabled;
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: false);
        },
        ToggleOriginalMedia = enabled =>
        {
            Settings.AirDropOriginalMedia = enabled;
            SettingsStore.Save(Settings);
            ApplySettings(syncRadioMode: false);
        },
        ToggleAirPlayEnabled = SetAirPlayEnabledWithCoupling,
        CopyLatestClipboardToPc = () =>
        {
            if (ClipboardHistory.Latest() is { } clip)
            {
                CopyHistoryItemToPc(clip);
                _dynamicIsland?.ShowClipboardNotice(new IslandClipboardItem(clip.Source, clip.Kind, $"Copied to PC: {clip.Title}", clip.Title, clip.IsLink ? clip.TextContent : null, clip.IsLink));
            }
        },
        EnableOrRepairService = () => _ = InstallOrRepairServiceAsync(),
        QuitAppRequested = QuitCleanly,
        SelectIslandTheme = themeId =>
        {
            Settings.IslandTheme = themeId;
            SettingsStore.Save(Settings);
            _dynamicIsland?.ApplyIslandTheme(Settings.IslandTheme);
            SyncDynamicIsland();
        },
        ToggleChromecastEnabled = SetChromecastEnabledWithCoupling,
        OpenCastWindow = () => ShowCastWindow(),
        StopCastSession = () => Chromecast.EndSession(),
        RunHardwareCheck = () =>
        {
            WifiCompatibility = Core.WifiCompatibility.ScanSystem();
            _capabilityReport = CapabilityDiagnostics.Evaluate(WifiCompatibility);
            _showCapabilityBanner = true;
            SyncDynamicIsland();
        },
        DismissCapabilityBanner = () =>
        {
            _showCapabilityBanner = false;
            SyncDynamicIsland();
        },
        SendMediaCommand = cmd =>
        {
            var resolved = ResolveIslandMediaInfo();
            var pm = BluetoothMedia.Snapshot;
            bool targetPhoneAms = pm.HasAmsConnection &&
                (string.Equals(_mediaSourcePref, "phone", StringComparison.OrdinalIgnoreCase) ||
                 (resolved is not null && string.Equals(resolved.SourceKind, "Phone", StringComparison.OrdinalIgnoreCase)));

            if (targetPhoneAms)
            {
                var amsCmd = cmd switch
                {
                    "playpause" => (AmsRemoteCommand?)AmsRemoteCommand.TogglePlayPause,
                    "next" => AmsRemoteCommand.NextTrack,
                    "prev" => AmsRemoteCommand.PreviousTrack,
                    "volup" => AmsRemoteCommand.VolumeUp,
                    "voldown" => AmsRemoteCommand.VolumeDown,
                    "mute" => AmsRemoteCommand.Pause,
                    _ => null,
                };
                if (amsCmd is { } c)
                {
                    _ = BluetoothMedia.SendAmsCommandAsync(c);
                    return;
                }
            }

            switch (cmd)
            {
                case "playpause":
                    SystemVitalsMonitor.SendMediaPlayPause();
                    _mediaDetector.NotifyPauseToggled();
                    _latestMedia = ActiveMediaSnapshot.None;
                    SyncDynamicIsland();
                    break;
                case "next":
                    SystemVitalsMonitor.SendMediaNext();
                    break;
                case "prev":
                    SystemVitalsMonitor.SendMediaPrev();
                    break;
                case "voldown":
                    SystemVitalsMonitor.SendVolumeDown();
                    break;
                case "mute":
                    SystemVitalsMonitor.SendVolumeMute();
                    break;
                case "volup":
                    SystemVitalsMonitor.SendVolumeUp();
                    break;
            }
            _ = RefreshMediaAfterDelayAsync();
        },
        SelectMediaSource = src =>
        {
            _mediaSourcePref = string.IsNullOrWhiteSpace(src) ? "auto" : src.Trim().ToLowerInvariant();
            SyncDynamicIsland();
        },
        TogglePhoneAudioToPc = enable => _ = TogglePhoneAudioToPcAsync(enable),
        ToggleClockFormat = use24 =>
        {
            Settings.ClockUse24Hour = use24;
            SettingsStore.Save(Settings);
            SyncDynamicIsland();
        },
        CopyClipboardEntry = id =>
        {
            var item = ClipboardHistory.Snapshot().FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is null) return;
            CopyHistoryItemToPc(item);
            _dynamicIsland?.ShowClipboardNotice(new IslandClipboardItem(item.Source, item.Kind, $"Copied: {item.Title}", item.Title, item.IsLink ? item.TextContent : null, item.IsLink));
        },
        OpenClipboardEntry = id =>
        {
            var item = ClipboardHistory.Snapshot().FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is not null) OpenHistoryItem(item);
        },
        ClearClipboardHistory = ClearClipboardHistory,
        ToggleClipboardEnabled = enabled =>
        {
            Settings.ClipboardEnabled = enabled;
            SettingsStore.Save(Settings);
            ApplyClipboardSettings();
            SyncDynamicIsland();
        },
        UpdateClipboardPin = (enabled, pin) =>
        {
            Settings.ClipboardPinEnabled = enabled;
            if (!string.IsNullOrWhiteSpace(pin))
                Settings.ClipboardPin = SettingsStore.NormalizePin(pin);
            else if (enabled && string.IsNullOrWhiteSpace(Settings.ClipboardPin))
                Settings.ClipboardPin = SettingsStore.GenerateRandomPin();
            SettingsStore.Save(Settings);
            ClipboardServer.UpdateMetadata(Settings);
            SyncDynamicIsland();
        },
        RegenerateClipboardPin = () =>
        {
            Settings.ClipboardPin = SettingsStore.GenerateRandomPin();
            SettingsStore.Save(Settings);
            ClipboardServer.UpdateMetadata(Settings);
            SyncDynamicIsland();
        },
        RevokeClipboardSessions = () =>
        {
            ClipboardServer.RevokeAllSessions();
            SyncDynamicIsland();
        },
        ToggleClipboardAutoCopy = enabled =>
        {
            Settings.ClipboardAutoCopy = enabled;
            SettingsStore.Save(Settings);
            SyncDynamicIsland();
        },
        ToggleClipboardAutoOpenLinks = enabled =>
        {
            Settings.ClipboardAutoOpenLinks = enabled;
            SettingsStore.Save(Settings);
            SyncDynamicIsland();
        },
        ToggleStartOnStartup = enabled =>
        {
            Settings.StartOnWindowsStartup = enabled;
            SettingsStore.Save(Settings);
            SettingsStore.ApplyWindowsStartup(enabled);
            SyncDynamicIsland();
        },
        TogglePluginEnabled = (id, enabled) =>
        {
            if (enabled)
            {
                if (!Settings.EnabledPluginIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                    Settings.EnabledPluginIds.Add(id);
            }
            else
            {
                Settings.EnabledPluginIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
            }
            SettingsStore.Save(Settings);
            var route = LanNetworkHelper.InspectActiveRoute(WifiCoordinator.CurrentWindowsSsid);
            Plugins.SetPluginEnabled(id, enabled, Settings, route.PrimaryIp ?? "");
            if (enabled) Plugins.SendLookAll(true);
            SyncDynamicIsland();
        },
        InstallPlugin = () =>
        {
            bool wasExpanded = _dynamicIsland?.CurrentMode == IslandDisplayMode.Expanded;
            if (_dynamicIsland is not null)
            {
                _dynamicIsland.CollapseHub();
                _dynamicIsland.Topmost = false;
            }
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select AiroNotch plugin (.zip)",
                    Filter = "Plugin Archive (*.zip)|*.zip",
                };
                if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    var (ok, msg, manifest) = Plugins.InstallFromFolderOrZip(dlg.FileName);
                    if (ok && manifest is not null)
                    {
                        if (!Settings.EnabledPluginIds.Contains(manifest.Id, StringComparer.OrdinalIgnoreCase))
                            Settings.EnabledPluginIds.Add(manifest.Id);
                        SettingsStore.Save(Settings);
                        var route = LanNetworkHelper.InspectActiveRoute(WifiCoordinator.CurrentWindowsSsid);
                        Plugins.ReloadCatalog(Settings);
                        Plugins.SetPluginEnabled(manifest.Id, true, Settings, route.PrimaryIp ?? "");
                    }
                    else
                    {
                        MessageBox.Show(msg, "AiroNotch Plugins", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    SyncDynamicIsland();
                }
            }
            finally
            {
                if (_dynamicIsland is not null)
                {
                    _dynamicIsland.Topmost = true;
                    if (wasExpanded) _dynamicIsland.ExpandHub(IslandHubTab.Tools);
                }
            }
        },
        UninstallPlugin = id =>
        {
            if (Plugins.UninstallPlugin(id))
            {
                Settings.EnabledPluginIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
                SettingsStore.Save(Settings);
                SyncDynamicIsland();
            }
        },
        OpenPluginsFolder = () =>
        {
            try
            {
                Directory.CreateDirectory(Plugins.UserPluginsDir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Plugins.UserPluginsDir) { UseShellExecute = true });
            }
            catch { }
        },
        AnswerPhoneCall = () => BluetoothCalls.Answer(Plugins),
        HangupPhoneCall = () => BluetoothCalls.Hangup(Plugins),
        TogglePhoneCallMute = () => BluetoothCalls.ToggleMute(Plugins),
        TogglePhoneCallAudioRoute = () => _ = BluetoothCalls.ToggleAudioRouteAsync(BluetoothMedia),
        DialPhoneCall = num =>
        {
            var phone = GetPermittedPhone(GetApprovedPartition().Permitted, requireCalls: true);
            if (phone is null)
            {
                _dynamicIsland?.ShowBluetoothConnectionNotice("Approve a phone with Calls permission in AiroNotch", connected: false);
                SyncDynamicIsland();
                return;
            }
            var matchedContact = BluetoothContacts.FindContact(num);
            var targetNum = matchedContact?.Phone ?? num;
            if (BluetoothCalls.Dial(targetNum, Plugins, phone.Name, phone.BluetoothAddress, matchedContact?.Name))
            {
                BluetoothContacts.RecordCallEntry(targetNum, matchedContact?.Name, "Outgoing");
            }
            else
            {
                _dynamicIsland?.ShowBluetoothConnectionNotice(BluetoothCalls.LastDialStatus, connected: false);
                SyncDynamicIsland();
            }
        },
        ScanBluetooth = () => _ = BluetoothHub.ScanAsync(includeNearbyBleSweep: true),
        StopBluetoothDiscovery = () =>
        {
            BluetoothHub.StopLiveDiscovery();
            SetExclusiveBluetoothControl(forScan: false);
        },
        SendBluetoothFile = () => BluetoothHubService.OpenBluetoothFileTransfer(),
        SyncBluetoothContacts = () => _ = SyncBluetoothContactsAsync(),
        SyncBluetoothRecents = () => _ = SyncBluetoothRecentCallsAsync(),
        AddBluetoothContact = (name, phone) => BluetoothContacts.AddOrUpdateContact(name, phone, "Quick Contact"),
        RepairBluetoothPermissions = () => _ = RepairBluetoothPermissionsAsync(),
        PairOrConnectBluetoothDevice = item =>
        {
            if (item.IsPaired)
            {
                var approved = BluetoothAccessProfile.ApproveOrUpdate(
                    Settings.ApprovedBluetoothDevices,
                    item.Id,
                    item.Name,
                    item.Kind,
                    item.BluetoothAddress,
                    item.IsBle);
                Settings.LastBluetoothName = approved.Name;
                Settings.LastBluetoothKind = approved.Kind;
                if (approved.BluetoothAddress != 0)
                    Settings.LastBluetoothAddress = approved.BluetoothAddress;
                if (!string.IsNullOrWhiteSpace(approved.Id))
                    Settings.LastBluetoothId = approved.Id;
                Settings.LastBluetoothIsBle = approved.IsBle;
                SettingsStore.Save(Settings);
                _ = TryAutoConnectPreviousBluetoothAsync(
                    isRetry: true,
                    specificProfileKey: BluetoothAccessProfile.GetProfileKey(approved));
                return;
            }
            BluetoothPairing.BeginRequest(new BtPairingTarget(
                item.Id, item.Name, item.Kind, item.BluetoothAddress, item.IsPaired, item.IsBle));
            SyncDynamicIsland();
        },
        RespondBluetoothPairing = (accept, pin, forceRePair) =>
            BluetoothPairing.RespondToPrompt(accept, pin, forceRePair),
        CancelBluetoothPairing = () => BluetoothPairing.Cancel(),
        SyncBluetoothMessages = () => _ = SyncBluetoothMessagesAsync(),
        SendBluetoothMessage = (to, body) => _ = SendBluetoothMessageAsync(to, body),
        ClearBluetoothNotifications = () =>
        {
            _btNotifications.Clear();
            SyncDynamicIsland();
        },
        DismissBluetoothNotification = uid =>
        {
            _btNotifications.RemoveAll(n => n.Uid == uid);
            _unackedMissedUids.Remove(uid);
            BluetoothMessages.RemoveById($"ancs-{uid}");
            _ = AppleAncs.PerformCallActionAsync(uid, positive: false);
            SyncDynamicIsland();
        },
        AcknowledgeUnreadMessages = () =>
        {
            BluetoothMessages.MarkAllRead();
            SyncDynamicIsland();
        },
        AcknowledgeMissedCalls = () =>
        {
            foreach (var u in _unackedMissedUids)
                _ackedMissedUids.Add(u);
            _unackedMissedUids.Clear();
            _unackedMissedExtra = 0;
            _missedBaselinePrimed = true;
            foreach (var r in BluetoothContacts.RecentCalls.Where(r => string.Equals(r.CallType, "Missed", StringComparison.OrdinalIgnoreCase)))
                _seenMissedKeys.Add($"{r.Phone}:{r.RawTimestamp}");
            SyncDynamicIsland();
        },
        RepairBluetooth = () => _ = RepairBluetoothAsync(),
        HealBluetooth = () => _ = RepairBluetoothAsync(),
        RetryBluetoothConnect = () => _ = TryAutoConnectPreviousBluetoothAsync(isRetry: true),
        ToggleBluetoothAutoConnect = enabled =>
        {
            Settings.BluetoothAutoConnect = enabled;
            SettingsStore.Save(Settings);
            SyncDynamicIsland();
        },
        ToggleStrictBluetoothProfile = enabled =>
        {
            Settings.StrictAppBluetoothProfileOnly = enabled;
            SettingsStore.Save(Settings);
            AppleAncs.Restart();
            var part = GetApprovedPartition();
            var phone = GetPermittedPhone(part.Permitted, requireCalls: true);
            if (phone is null)
            {
                BluetoothCalls.ClearCall();
                BluetoothCalls.SetActivePhoneAddress(0);
            }
            else
            {
                BluetoothCalls.SetActivePhoneAddress(phone.BluetoothAddress);
            }
            _ = BluetoothMedia.RefreshAudioSinkAvailabilityAsync(GetMediaPermittedDevices(part.Permitted));
            SyncDynamicIsland();
        },
        SetBluetoothProfilePermission = (profileKey, permName, value) =>
        {
            if (BluetoothAccessProfile.SetPermission(Settings.ApprovedBluetoothDevices, profileKey, permName, value))
            {
                SettingsStore.Save(Settings);
                var part = GetApprovedPartition();
                if (permName == "calls" && !value)
                {
                    BluetoothCalls.ClearCall();
                    BluetoothCalls.SetActivePhoneAddress(GetPermittedPhone(part.Permitted, requireCalls: true)?.BluetoothAddress ?? 0);
                }
                if (permName == "media")
                    _ = BluetoothMedia.RefreshAudioSinkAvailabilityAsync(GetMediaPermittedDevices(part.Permitted));
                SyncDynamicIsland();
            }
        },
        RemoveApprovedBluetoothDevice = profileKey =>
        {
            var removed = BluetoothAccessProfile.Remove(Settings.ApprovedBluetoothDevices, profileKey);
            if (removed is not null)
            {
                if (removed.BluetoothAddress != 0)
                    _autoSyncedPhones.Remove(removed.BluetoothAddress);
                if (Settings.LastBluetoothAddress == removed.BluetoothAddress ||
                    string.Equals(BluetoothAccessProfile.NormalizeKey(Settings.LastBluetoothName), BluetoothAccessProfile.NormalizeKey(removed.Name), StringComparison.Ordinal))
                {
                    Settings.LastBluetoothAddress = 0;
                    Settings.LastBluetoothName = "";
                    Settings.LastBluetoothId = "";
                }
                SettingsStore.Save(Settings);
                AppleAncs.Restart();
                var part = GetApprovedPartition();
                if (GetPermittedPhone(part.Permitted) is null)
                {
                    BluetoothContacts.ClearRecentCalls();
                    BluetoothCalls.ClearCall();
                    BluetoothCalls.SetActivePhoneAddress(0);
                    _btNotifications.Clear();
                    _unackedMissedUids.Clear();
                    _unackedMissedExtra = 0;
                    _missedBaselinePrimed = false;
                }
                _ = BluetoothMedia.RefreshAudioSinkAvailabilityAsync(GetMediaPermittedDevices(part.Permitted));
                _dynamicIsland?.ShowBluetoothConnectionNotice($"{removed.Name} removed from app profile", connected: false);
                SyncDynamicIsland();
            }
        },
        ConnectApprovedBluetoothDevice = profileKey => _ = TryAutoConnectPreviousBluetoothAsync(isRetry: true, specificProfileKey: profileKey),
        ApproveBlockedBluetoothDevice = item =>
        {
            BluetoothPairing.BeginRequest(new BtPairingTarget(
                item.Id, item.Name, item.Kind, item.BluetoothAddress, IsPaired: true, IsBle: item.IsBle));
            SyncDynamicIsland();
        },
        ToggleBluetoothEnabled = enabled => _ = SetSystemBluetoothEnabledAsync(enabled),
        TurnOnSystemBluetooth = () => _ = TurnOnSystemBluetoothAsync(),
        RepairWifi = () => _ = RepairWifiAsync(),
        FullRepair = () => _ = FullRepairAsync(),
        CopyStringToPc = text =>
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            SuppressClipboardEcho();
            PcClipboard.TryWriteText(text);
            _suppressClipSeq = ClipWatch.SequenceNumber();
        },
        BrowseSaveFolder = () =>
        {
            bool wasExpanded = _dynamicIsland?.CurrentMode == IslandDisplayMode.Expanded;
            if (_dynamicIsland is not null)
            {
                _dynamicIsland.CollapseHub();
                _dynamicIsland.Topmost = false;
            }
            try
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Select AiroNotch download folder",
                    InitialDirectory = Directory.Exists(Settings.SaveFolder)
                        ? Settings.SaveFolder
                        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                };
                if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
                {
                    Settings.SaveFolder = dlg.FolderName;
                    try { Directory.CreateDirectory(Settings.SaveFolder); } catch { }
                    SettingsStore.Save(Settings);
                    ApplySettings(syncRadioMode: false);
                    if (Settings.QuickShareEnabled && QuickShare.Running)
                        _ = RestartQuickShareAsync();
                    SyncDynamicIsland();
                }
            }
            finally
            {
                if (_dynamicIsland is not null)
                {
                    _dynamicIsland.Topmost = true;
                    if (wasExpanded) _dynamicIsland.ExpandHub(IslandHubTab.Tools);
                }
            }
        },
        DismissSwitchWarning = ClearSwitchWarnings,
        ToggleActiveServicePower = enabled =>
            EnableNearbyServiceWithCoupling(IsQuickShareMode, enabled),
        ToggleIslandAutoHide = enabled =>
        {
            Settings.IslandAutoHide = enabled;
            SettingsStore.Save(Settings);
            SyncDynamicIsland();
        },
        ToggleAutoRepairNetwork = enabled =>
        {
            Settings.AutoRepairOnNetworkSwitch = enabled;
            SettingsStore.Save(Settings);
            SyncDynamicIsland();
        },
        ToggleIncomingCallTune = enabled =>
        {
            Settings.IncomingCallTuneEnabled = enabled;
            SettingsStore.Save(Settings);
            if (!enabled)
                AirDropSoundPlayer.StopIncomingCallTune();
            else if (BluetoothCalls.CurrentCall is { State: PluginCallState.Incoming, IsSilent: false })
                AirDropSoundPlayer.StartIncomingCallTune();
            SyncDynamicIsland();
        },
    };

    async Task RefreshActiveMediaAsync()
    {
        if (_pollingMedia || _isExiting) return;
        _pollingMedia = true;
        try
        {
            var nextMedia = await Task.Run(() => _mediaDetector.Sample());
            bool mediaChanged = nextMedia.IsPlaying != _latestMedia.IsPlaying ||
                                !string.Equals(nextMedia.Title, _latestMedia.Title, StringComparison.Ordinal);
            if (mediaChanged)
            {
                _latestMedia = nextMedia;
                SyncDynamicIsland();
            }
        }
        finally
        {
            _pollingMedia = false;
        }
    }

    async Task RefreshMediaAfterDelayAsync()
    {
        await Task.Delay(780);
        await RefreshActiveMediaAsync();
    }

    async Task TogglePhoneAudioToPcAsync(bool enable)
    {
        await BluetoothMedia.RefreshAudioSinkAvailabilityAsync(BluetoothHub.Devices);
        var (ok, status) = await BluetoothMedia.ToggleAudioStreamToPcAsync(enable);
        if (!ok && !string.IsNullOrWhiteSpace(status))
            AppLogger.Write("media", status);
        SyncDynamicIsland();
    }
}
