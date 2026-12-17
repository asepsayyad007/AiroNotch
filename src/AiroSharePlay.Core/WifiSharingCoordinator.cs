using System.Collections.Concurrent;
using Windows.Devices.Radios;

namespace AiroSharePlay.Core;

/// <summary>
/// Dedicated Wi-Fi + Sharing Coordinator service that owns Wi-Fi credentials, Windows/Service
/// synchronization, seamless network transitions, and automatic rebinding notifications for LAN
/// sharing services (AirPlay, Chromecast, Clipboard, Quick Share) whenever Wi-Fi links change.
/// </summary>
public sealed class WifiSharingCoordinator
{
    readonly WifiCredentialStore _vault;
    readonly ServiceBridge _service;
    readonly ConcurrentDictionary<string, DateTime> _forgottenUntilUtc = new(StringComparer.Ordinal);
    readonly object _gate = new();

    ParsedWifiState? _windowsWifiState;
    ParsedWifiState? _serviceWifiState;
    string _windowsSsid = "";
    string _lastStableNetworkKey = "";
    bool _windowsScanning;
    bool _refreshingWindows;
    bool _serviceConnected;
    bool _radioOn;
    string _radioState = "";
    bool _airDropEnabled;
    string _airDropMode = "concurrent";
    string _lastConnectSsid = "";
    bool _systemWifiOn = true;
    bool _isSystemRadioToggling;
    Radio? _wifiRadio;

    public event Action? StateChanged;
    public event Action<string, string>? ConnectError;
    public event Action<bool>? LanNetworkChanged;
    public event Action<string>? Log;

    public WifiSharingCoordinator(WifiCredentialStore vault, ServiceBridge service)
    {
        _vault = vault;
        _service = service;
    }

    public bool SystemWifiRadioOn
    {
        get { lock (_gate) return _systemWifiOn; }
    }

    public bool IsSystemRadioToggling
    {
        get { lock (_gate) return _isSystemRadioToggling; }
    }

    public void StartRadioMonitor()
    {
        _ = AttachWifiRadioWatcherAsync();
    }

    async Task AttachWifiRadioWatcherAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
            var wf = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
            if (wf is null) return;
            bool radioOn = wf.State == RadioState.On;
            Radio? prev;
            bool changed;
            lock (_gate)
            {
                changed = _systemWifiOn != radioOn;
                _systemWifiOn = radioOn;
                if (ReferenceEquals(_wifiRadio, wf)) return;
                prev = _wifiRadio;
                _wifiRadio = wf;
            }
            if (prev is not null)
                try { prev.StateChanged -= OnWifiRadioStateChanged; } catch { }
            wf.StateChanged += OnWifiRadioStateChanged;
            if (changed) StateChanged?.Invoke();
        }
        catch { }
    }

    void OnWifiRadioStateChanged(Radio sender, object args)
    {
        bool radioOn = sender.State == RadioState.On;
        bool changed;
        lock (_gate)
        {
            changed = _systemWifiOn != radioOn;
            _systemWifiOn = radioOn;
            if (!radioOn)
            {
                _windowsSsid = "";
                _windowsScanning = false;
                if (_windowsWifiState is not null)
                    _windowsWifiState = _windowsWifiState with { Ssid = "", WifiStatus = "", IpAddress = "", Networks = [] };
            }
        }
        if (changed)
        {
            Log?.Invoke($"System Wi-Fi radio {(radioOn ? "ON" : "OFF")}");
            StateChanged?.Invoke();
            LanNetworkChanged?.Invoke(true);
            if (radioOn)
                _ = Task.Run(async () =>
                {
                    await Task.Delay(550).ConfigureAwait(false);
                    await RefreshWindowsWifiAsync(forceScan: true).ConfigureAwait(false);
                });
        }
    }

    public async Task<bool> SetSystemWifiOnAsync(bool turnOn, CancellationToken ct = default)
    {
        lock (_gate) _isSystemRadioToggling = true;
        StateChanged?.Invoke();
        bool ok = false;
        try
        {
            ok = await WindowsWifiManager.SetSystemWifiRadioOnAsync(turnOn, ct).ConfigureAwait(false);
            lock (_gate)
            {
                if (ok) _systemWifiOn = turnOn;
                if (ok && !turnOn)
                {
                    _windowsSsid = "";
                    _windowsScanning = false;
                    if (_windowsWifiState is not null)
                        _windowsWifiState = _windowsWifiState with { Ssid = "", WifiStatus = "", IpAddress = "", Networks = [] };
                }
            }
            StateChanged?.Invoke();
            if (ok)
            {
                LanNetworkChanged?.Invoke(true);
                if (turnOn)
                {
                    await Task.Delay(550, ct).ConfigureAwait(false);
                    await RefreshWindowsWifiAsync(forceScan: true).ConfigureAwait(false);
                    LanNetworkChanged?.Invoke(true);
                }
            }
        }
        finally
        {
            lock (_gate) _isSystemRadioToggling = false;
            StateChanged?.Invoke();
        }
        return ok;
    }

    public string CurrentWindowsSsid => _windowsSsid;
    public string LastConnectSsid => _lastConnectSsid;
    public string EffectiveMode => _serviceWifiState?.EffectiveMode ?? "";
    public bool HasCachedNetworks =>
        (IsServiceWifiManaged ? _serviceWifiState?.Networks.Count : _windowsWifiState?.Networks.Count) > 0;
    public bool IsServiceWifiManaged =>
        _airDropEnabled && _serviceConnected && _radioOn &&
        string.Equals(_serviceWifiState?.EffectiveMode, "concurrent", StringComparison.OrdinalIgnoreCase);

    public void UpdateServiceFlags(bool serviceConnected, bool radioOn, string radioState, bool airDropEnabled, string airDropMode)
    {
        bool changed;
        lock (_gate)
        {
            changed = _serviceConnected != serviceConnected || _radioOn != radioOn ||
                      !string.Equals(_radioState, radioState, StringComparison.Ordinal) ||
                      _airDropEnabled != airDropEnabled || !string.Equals(_airDropMode, airDropMode, StringComparison.OrdinalIgnoreCase);
            _serviceConnected = serviceConnected;
            _radioOn = radioOn;
            _radioState = radioState ?? "";
            _airDropEnabled = airDropEnabled;
            _airDropMode = string.IsNullOrWhiteSpace(airDropMode) ? "concurrent" : airDropMode;
        }
        if (changed) StateChanged?.Invoke();
    }

    public void HandleServiceState(System.Text.Json.Nodes.JsonObject stateObj)
    {
        var parsed = WifiStateParser.Parse(stateObj, _windowsSsid);
        string networkKey;
        bool shouldEmitLanChanged = false;
        bool leftActiveRadio = false;
        lock (_gate)
        {
            bool wasActive = _radioOn || _radioState == "starting";
            _serviceWifiState = parsed;
            _radioOn = parsed.Radio == "on";
            if (!string.IsNullOrEmpty(parsed.Radio)) _radioState = parsed.Radio;
            leftActiveRadio = wasActive && parsed.Radio is "off" or "error" or "";
            networkKey = $"{parsed.WifiStatus}|{parsed.Ssid}|{parsed.IpAddress}|{parsed.EffectiveMode}";
            if (!string.IsNullOrEmpty(parsed.WifiStatus) && networkKey != _lastStableNetworkKey)
            {
                _lastStableNetworkKey = networkKey;
                shouldEmitLanChanged = parsed.WifiStatus == "connected";
            }
        }
        if (leftActiveRadio) _ = RefreshWindowsWifiAfterHandbackAsync();
        if (shouldEmitLanChanged) LanNetworkChanged?.Invoke(true);
        StateChanged?.Invoke();
    }

    async Task RefreshWindowsWifiAfterHandbackAsync()
    {
        await RefreshWindowsWifiAsync(forceScan: true);
        await Task.Delay(2500);
        if (!IsServiceWifiManaged)
            await RefreshWindowsWifiAsync(forceScan: false);
    }

    public void HandleServiceReply(System.Text.Json.Nodes.JsonObject replyObj)
    {
        var req = (string?)replyObj["do"] ?? "";
        var err = (string?)replyObj["error"] ?? "";
        if (string.IsNullOrWhiteSpace(err)) return;
        if (req == "wifi-connect")
        {
            var ssid = (string?)replyObj["ssid"] ?? _lastConnectSsid;
            if (string.Equals(err, "password needed", StringComparison.OrdinalIgnoreCase))
            {
                // Check if our vault or current Windows profile already knows the key before bothering the user.
                if (!string.IsNullOrWhiteSpace(ssid) && TryResolveCredential(ssid, out var pass, out var open, out var auto, out var hidden))
                {
                    Log?.Invoke($"Auto-supplying stored credential for '{ssid}' after service prompt");
                    _ = _service.WifiRememberAsync(ssid, pass, open, auto, hidden);
                    _service.WifiConnect(ssid, pass, auto, hidden);
                    return;
                }
                ConnectError?.Invoke(ssid, "password needed");
                return;
            }
            ConnectError?.Invoke(ssid, WifiStateParser.FormatWifiError(err));
        }
        else if (req == "wifi-scan")
        {
            ConnectError?.Invoke("", WifiStateParser.FormatWifiError(err));
        }
    }

    /// <summary>
    /// Imports any readable current-user Windows Wi-Fi secret(s) and pushes all vault credentials
    /// to AiroSharePlayService before activating AirDrop / Concurrent Wi-Fi so the service never
    /// falls back to On-Demand or drops PC internet due to per-user DPAPI profile protection.
    /// </summary>
    public async Task SyncCredentialsToServiceAsync()
    {
        try
        {
            // Import current connected Windows profile secret (safe no-op if already in vault or unreadable)
            await Task.Run(() =>
            {
                var currentSsid = _windowsSsid;
                if (string.IsNullOrWhiteSpace(currentSsid))
                    currentSsid = WifiStateParser.QueryWindowsWifiSsid();
                if (!string.IsNullOrWhiteSpace(currentSsid) && !IsForgotten(currentSsid))
                {
                    if (WindowsWifiManager.TryReadProfileSecret(currentSsid, out var pass, out var open, out var auto, out var hidden))
                        _vault.Save(currentSsid, pass, open, auto, hidden);
                }
            });

            if (!_serviceConnected) return;

            var items = _vault.Snapshot();
            var tasks = new List<Task<bool>>();
            foreach (var item in items)
            {
                if (IsForgotten(item.Ssid)) continue;
                tasks.Add(_service.WifiRememberAsync(item.Ssid, item.Passphrase, item.Open, item.AutoConnect, item.Hidden));
            }
            if (tasks.Count > 0)
                await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Credential sync skipped: {ex.Message}");
        }
    }

    public async Task RefreshWindowsWifiAsync(bool forceScan = false, bool waitIfBusy = false)
    {
        if (waitIfBusy)
        {
            int waited = 0;
            while (_refreshingWindows && waited < 4000)
            {
                await Task.Delay(100);
                waited += 100;
            }
        }
        if (_refreshingWindows && !forceScan) return;
        _refreshingWindows = true;
        try
        {
            if (IsServiceWifiManaged)
            {
                var ssid = await Task.Run(WifiStateParser.QueryWindowsWifiSsid);
                if (!string.Equals(_windowsSsid, ssid, StringComparison.Ordinal))
                {
                    _windowsSsid = ssid;
                    if (_service.LastState is not null)
                        _serviceWifiState = WifiStateParser.Parse(_service.LastState, _windowsSsid);
                    StateChanged?.Invoke();
                }
                return;
            }

            bool sysOn = await WindowsWifiManager.CheckSystemWifiRadioOnAsync().ConfigureAwait(false);
            lock (_gate) _systemWifiOn = sysOn;
            if (!sysOn)
            {
                lock (_gate)
                {
                    _windowsSsid = "";
                    _windowsScanning = false;
                    _windowsWifiState = new ParsedWifiState(
                        Radio: "off", Mode: !_airDropEnabled ? "off" : _airDropMode, EffectiveMode: "off",
                        ConcurrentFallback: "", StationRetained: false, StationTapId: "", Ssid: "", WifiStatus: "",
                        SecurityText: "", IpAddress: "", Gateway: "", Scanning: false, WifiError: "",
                        CardCannotKeepWifi: false, Networks: [], KnownNetworks: []);
                }
                StateChanged?.Invoke();
                return;
            }

            if (forceScan)
            {
                _windowsScanning = true;
                StateChanged?.Invoke();
            }

            var winState = forceScan
                ? await WindowsWifiManager.ScanAsync()
                : await Task.Run(() => WindowsWifiManager.QueryState(
                    mode: !_airDropEnabled ? "off" : _airDropMode,
                    effectiveMode: !_airDropEnabled ? "off" : (_radioOn ? (_serviceWifiState?.EffectiveMode ?? _airDropMode) : "off"),
                    radio: _radioOn ? "on" : "off"));

            // Ensure currently connected profile secret is cached in vault once if readable by user session
            if (!string.IsNullOrWhiteSpace(winState.Ssid) && !_vault.Contains(winState.Ssid) && !IsForgotten(winState.Ssid))
            {
                _ = Task.Run(() =>
                {
                    if (WindowsWifiManager.TryReadProfileSecret(winState.Ssid, out var p, out var open, out var auto, out var hidden))
                    {
                        _vault.Save(winState.Ssid, p, open, auto, hidden);
                        if (_serviceConnected)
                            _ = _service.WifiRememberAsync(winState.Ssid, p, open, auto, hidden);
                    }
                });
            }

            bool connectedChanged = !string.Equals(_windowsSsid, winState.Ssid, StringComparison.Ordinal) ||
                                    !string.Equals(_windowsWifiState?.IpAddress, winState.IpAddress, StringComparison.Ordinal);
            _windowsWifiState = winState;
            _windowsSsid = winState.Ssid;
            _windowsScanning = false;
            if (connectedChanged && winState.WifiStatus == "connected")
                LanNetworkChanged?.Invoke(true);
            StateChanged?.Invoke();
        }
        catch
        {
            _windowsScanning = false;
        }
        finally
        {
            _refreshingWindows = false;
        }
    }

    public void Scan(string? ssid = null)
    {
        if (IsServiceWifiManaged) _service.WifiScan(ssid);
        else _ = RefreshWindowsWifiAsync(forceScan: true);
    }

    public async Task ConnectAsync(string ssid, string? password, bool? autoConnect, bool hidden)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return;
        _forgottenUntilUtc.TryRemove(ssid, out _);
        _lastConnectSsid = ssid;

        string? resolvedPassword = password;
        bool resolvedOpen = false;
        bool resolvedAuto = autoConnect ?? true;
        bool resolvedHidden = hidden;

        if (!string.IsNullOrEmpty(password))
        {
            _vault.Save(ssid, password, open: false, autoConnect: resolvedAuto, hidden: resolvedHidden);
        }
        else if (TryResolveCredential(ssid, out var storedPass, out var storedOpen, out var storedAuto, out var storedHidden))
        {
            resolvedPassword = storedPass;
            resolvedOpen = storedOpen;
            if (autoConnect is null) resolvedAuto = storedAuto;
            resolvedHidden = hidden || storedHidden;
        }

        if (_serviceConnected)
            await _service.WifiRememberAsync(ssid, resolvedPassword, resolvedOpen, resolvedAuto, resolvedHidden);

        if (IsServiceWifiManaged)
        {
            _service.WifiConnect(ssid, resolvedPassword, autoConnect, resolvedHidden);
            return;
        }

        var err = await WindowsWifiManager.ConnectAsync(ssid, resolvedPassword, autoConnect, resolvedHidden);
        if (string.IsNullOrWhiteSpace(err))
        {
            // Persist open / newly connected profile secret cleanly
            var nowOpen = resolvedOpen || string.IsNullOrEmpty(resolvedPassword);
            if (!string.IsNullOrEmpty(resolvedPassword) || nowOpen)
            {
                if (!string.IsNullOrEmpty(resolvedPassword))
                    _vault.Save(ssid, resolvedPassword, open: false, autoConnect: resolvedAuto, hidden: resolvedHidden);
                else if (WindowsWifiManager.TryReadProfileSecret(ssid, out var p, out var o, out var a, out var h))
                    _vault.Save(ssid, p, o, a, h);
                else
                    _vault.Save(ssid, null, open: true, autoConnect: resolvedAuto, hidden: resolvedHidden);

                if (_serviceConnected)
                {
                    var latest = _vault.Get(ssid);
                    if (latest is not null)
                        _ = _service.WifiRememberAsync(latest.Ssid, latest.Passphrase, latest.Open, latest.AutoConnect, latest.Hidden);
                }
            }
            await RefreshWindowsWifiAsync(forceScan: false);
            LanNetworkChanged?.Invoke(true);
            return;
        }

        // If cached password was rejected, clear stale secret and ask once cleanly
        if (!string.IsNullOrEmpty(resolvedPassword) && string.IsNullOrEmpty(password))
        {
            _vault.Remove(ssid);
            ConnectError?.Invoke(ssid, "password needed");
        }
        else
        {
            ConnectError?.Invoke(ssid, err);
        }
        await RefreshWindowsWifiAsync(forceScan: false);
    }

    public async Task DisconnectAsync()
    {
        if (IsServiceWifiManaged)
        {
            _service.WifiDisconnect();
            return;
        }
        await WindowsWifiManager.DisconnectAsync();
        await Task.Delay(350);
        await RefreshWindowsWifiAsync(forceScan: false);
    }

    public async Task ForgetAsync(string ssid)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return;
        _forgottenUntilUtc[ssid] = DateTime.UtcNow.AddSeconds(8);
        _vault.Remove(ssid);
        if (_serviceConnected) _service.WifiForget(ssid);
        StateChanged?.Invoke();

        await WindowsWifiManager.ForgetAsync(ssid);
        await RefreshWindowsWifiAsync(forceScan: false, waitIfBusy: true);
    }

    public async Task SetAutoConnectAsync(string ssid, bool auto)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return;
        _vault.SetAutoConnect(ssid, auto);
        if (IsServiceWifiManaged)
        {
            _service.WifiSetAuto(ssid, auto);
            return;
        }
        await WindowsWifiManager.SetAutoConnectAsync(ssid, auto);
        await RefreshWindowsWifiAsync(forceScan: false);
    }

    public ParsedWifiState BuildEffectiveState()
    {
        ParsedWifiState raw;
        string radioStateSnapshot;
        bool winScan;
        bool svcManaged;
        lock (_gate)
        {
            svcManaged = IsServiceWifiManaged;
            raw = svcManaged && _serviceWifiState is not null
                ? _serviceWifiState
                : (_windowsWifiState ?? _serviceWifiState ?? WifiStateParser.Parse(_service.LastState, _windowsSsid));
            radioStateSnapshot = _radioState;
            winScan = _windowsScanning;
        }
        var effectiveRaw = raw with { Scanning = svcManaged ? raw.Scanning : winScan };
        var merged = MergeVaultAndFilterForgotten(effectiveRaw);
        return string.IsNullOrEmpty(radioStateSnapshot)
            ? merged
            : merged with { Radio = radioStateSnapshot };
    }

    public ParsedWifiState MergeVaultAndFilterForgotten(ParsedWifiState state)
    {
        var now = DateTime.UtcNow;
        var hiddenSsids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kv in _forgottenUntilUtc.ToArray())
        {
            if (kv.Value > now) hiddenSsids.Add(kv.Key);
            else _forgottenUntilUtc.TryRemove(kv.Key, out _);
        }

        var vaultItems = _vault.Snapshot().ToDictionary(v => v.Ssid, StringComparer.Ordinal);

        var networks = state.Networks.Select(n =>
        {
            bool forgotten = hiddenSsids.Contains(n.Ssid);
            bool inVault = !forgotten && vaultItems.TryGetValue(n.Ssid, out var v);
            SavedWifiCredential? vaultCred = inVault ? vaultItems[n.Ssid] : null;
            return n with
            {
                Saved = !forgotten && (n.Saved || inVault),
                Auto = !forgotten && (vaultCred?.AutoConnect ?? n.Auto),
                Connected = !forgotten && n.Connected,
            };
        }).ToList();

        var known = state.KnownNetworks
            .Where(k => !hiddenSsids.Contains(k.Ssid))
            .ToList();

        foreach (var v in vaultItems.Values)
        {
            if (hiddenSsids.Contains(v.Ssid)) continue;
            if (!known.Any(k => string.Equals(k.Ssid, v.Ssid, StringComparison.Ordinal)))
            {
                known.Add(new ParsedKnownNetwork(
                    v.Ssid,
                    v.AutoConnect,
                    v.Hidden,
                    string.Equals(v.Ssid, state.Ssid, StringComparison.Ordinal) && state.WifiStatus == "connected"));
            }
        }

        bool forgetConnected = !string.IsNullOrWhiteSpace(state.Ssid) && hiddenSsids.Contains(state.Ssid);
        return state with
        {
            Ssid = forgetConnected ? "" : state.Ssid,
            WifiStatus = forgetConnected ? "" : state.WifiStatus,
            Networks = networks,
            KnownNetworks = known,
        };
    }

    bool TryResolveCredential(string ssid, out string? passphrase, out bool open, out bool autoConnect, out bool hidden)
    {
        if (_vault.Get(ssid) is { } cred && (cred.Open || !string.IsNullOrEmpty(cred.Passphrase)))
        {
            passphrase = cred.Passphrase;
            open = cred.Open;
            autoConnect = cred.AutoConnect;
            hidden = cred.Hidden;
            return true;
        }
        if (WindowsWifiManager.TryReadProfileSecret(ssid, out passphrase, out open, out autoConnect, out hidden))
        {
            _vault.Save(ssid, passphrase, open, autoConnect, hidden);
            return true;
        }
        passphrase = null;
        open = false;
        autoConnect = true;
        hidden = false;
        return false;
    }

    bool IsForgotten(string ssid) =>
        _forgottenUntilUtc.TryGetValue(ssid, out var until) && until > DateTime.UtcNow;
}
