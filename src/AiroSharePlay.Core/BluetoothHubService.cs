using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace AiroSharePlay.Core;

public sealed record BluetoothDeviceItem(
    string Id,
    string Name,
    string Kind, // Phone | Audio | Device
    bool SupportsCalls,
    bool Connected,
    int? BatteryPercent = null,
    string Address = "",
    ulong BluetoothAddress = 0,
    string Model = "",
    string Manufacturer = "",
    string Transport = "",
    bool IsCharging = false,
    int ChargeDelta = 0,
    bool IsBatteryPending = false);

public sealed record BluetoothNearbyItem(
    string Id,
    string Name,
    string Kind,
    int SignalDbm,
    bool IsPaired,
    ulong BluetoothAddress = 0,
    bool IsBle = true);

/// <summary>
/// Built-in Windows Bluetooth device discovery, Hands-Free phone detection, and OBEX file transfer.
/// Runs independently of the plugin system as a core AiroNotch feature.
/// </summary>
public sealed class BluetoothHubService : IDisposable
{
    readonly object _gate = new();
    List<BluetoothDeviceItem> _devices = [];
    List<BluetoothNearbyItem> _nearby = [];
    bool _isScanning;
    bool _hasInitialScan;
    bool _rescanPending;
    bool _disposed;
    bool _isSystemRadioOn = true;
    bool _hasCheckedRadio;
    Radio? _btRadio;
    string _statusText = "Ready";
    AppleAncsService? _ancs;
    DeviceWatcher? _classicWatcher;
    DeviceWatcher? _bleWatcher;
    bool _classicEnumerated;
    bool _bleEnumerated;
    CancellationTokenSource? _refreshDebounceCts;
    CancellationTokenSource? _liveDiscoveryCts;
    CancellationTokenSource? _pnpBatteryCts;

    public event Action? StateChanged;
    public event Action<BluetoothDeviceItem>? DeviceConnected;
    public event Action<BluetoothDeviceItem>? DeviceDisconnected;
    public event Action<bool>? ExclusiveDiscoveryChanged;
    public event Action<BluetoothDeviceItem, bool>? DeviceChargingChanged;
    public event Action<BluetoothDeviceItem, int>? ChargeTargetReached;
    public event Action<bool>? SystemRadioChanged;

    readonly MobileBatteryTracker _batteryTracker = new();
    readonly Dictionary<string, DateTime> _connectedSinceUtc = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _verifiedBatteryKeys = new(StringComparer.OrdinalIgnoreCase);
    public static readonly TimeSpan PhonePnpBatteryGrace = TimeSpan.FromSeconds(7);

    public void StopLiveDiscovery()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _liveDiscoveryCts;
            _liveDiscoveryCts = null;
        }
        try { cts?.Cancel(); cts?.Dispose(); } catch { }
    }

    public void StartMonitoring()
    {
        lock (_gate)
        {
            if (_disposed || _classicWatcher is not null || _bleWatcher is not null) return;
            try
            {
                _classicEnumerated = false;
                _classicWatcher = DeviceInformation.CreateWatcher(
                    BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
                _classicWatcher.Added += (_, _) => { if (_classicEnumerated) ScheduleRefresh(1800); };
                _classicWatcher.Removed += (_, _) => ScheduleRefresh(1800);
                _classicWatcher.EnumerationCompleted += (_, _) => _classicEnumerated = true;
                _classicWatcher.Start();
            }
            catch { }

            try
            {
                _bleEnumerated = false;
                _bleWatcher = DeviceInformation.CreateWatcher(
                    BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
                _bleWatcher.Added += (_, _) => { if (_bleEnumerated) ScheduleRefresh(1800); };
                _bleWatcher.Removed += (_, _) => ScheduleRefresh(1800);
                _bleWatcher.EnumerationCompleted += (_, _) => _bleEnumerated = true;
                _bleWatcher.Start();
            }
            catch { }

            if (_pnpBatteryCts is null)
            {
                var cts = new CancellationTokenSource();
                _pnpBatteryCts = cts;
                _ = Task.Run(() => PollConnectedBatteryPnpLoopAsync(cts.Token));
            }
            _ = Task.Run(AttachRadioWatcherAsync);
        }
    }

    async Task AttachRadioWatcherAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (bt is null) return;
            Radio? prev;
            lock (_gate)
            {
                if (_disposed || ReferenceEquals(_btRadio, bt)) return;
                prev = _btRadio;
                _btRadio = bt;
            }
            if (prev is not null)
                try { prev.StateChanged -= OnBluetoothRadioStateChanged; } catch { }
            bt.StateChanged += OnBluetoothRadioStateChanged;
        }
        catch { }
    }

    void OnBluetoothRadioStateChanged(Radio sender, object args)
    {
        bool radioOn = sender.State == RadioState.On;
        bool changed;
        lock (_gate)
        {
            changed = !_hasCheckedRadio || _isSystemRadioOn != radioOn;
            _isSystemRadioOn = radioOn;
            _hasCheckedRadio = true;
            if (!radioOn)
                _statusText = "System Bluetooth is Off";
        }
        if (!radioOn)
            StopLiveDiscovery();
        if (changed)
            SystemRadioChanged?.Invoke(radioOn);
        ScheduleRefresh(60);
    }

    public static async Task<bool> CheckSystemRadioOnAsync(CancellationToken ct = default)
    {
        try
        {
            var radios = await Radio.GetRadiosAsync().AsTask(ct).ConfigureAwait(false);
            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (bt is not null)
                return bt.State == RadioState.On;
        }
        catch { }

        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(ct).ConfigureAwait(false);
            if (adapter is not null)
                return true;
        }
        catch { }
        return false;
    }

    public static async Task<bool> SetSystemRadioOnAsync(bool turnOn, CancellationToken ct = default)
    {
        try
        {
            await Radio.RequestAccessAsync().AsTask(ct).ConfigureAwait(false);
            var radios = await Radio.GetRadiosAsync().AsTask(ct).ConfigureAwait(false);
            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (bt is null) return false;
            var res = await bt.SetStateAsync(turnOn ? RadioState.On : RadioState.Off).AsTask(ct).ConfigureAwait(false);
            return res == RadioAccessStatus.Allowed && bt.State == (turnOn ? RadioState.On : RadioState.Off);
        }
        catch
        {
            return false;
        }
    }

    public void ClearStateForDisabled()
    {
        StopLiveDiscovery();
        List<BluetoothDeviceItem> cleared;
        lock (_gate)
        {
            cleared = [.. _devices];
            _devices = [];
            _nearby = [];
            _statusText = "Bluetooth is Off";
            _connectedSinceUtc.Clear();
            _verifiedBatteryKeys.Clear();
        }
        foreach (var d in cleared)
            _batteryTracker.Clear(d.Name);
        StateChanged?.Invoke();
    }

    public void StopMonitoring()
    {
        DeviceWatcher? cw;
        DeviceWatcher? bw;
        CancellationTokenSource? cts;
        CancellationTokenSource? pnpCts;
        Radio? btRadio;
        lock (_gate)
        {
            cw = _classicWatcher;
            bw = _bleWatcher;
            _classicWatcher = null;
            _bleWatcher = null;
            cts = _refreshDebounceCts;
            _refreshDebounceCts = null;
            pnpCts = _pnpBatteryCts;
            _pnpBatteryCts = null;
            btRadio = _btRadio;
            _btRadio = null;
        }
        if (btRadio is not null)
            try { btRadio.StateChanged -= OnBluetoothRadioStateChanged; } catch { }
        try { cts?.Cancel(); cts?.Dispose(); } catch { }
        try { pnpCts?.Cancel(); pnpCts?.Dispose(); } catch { }
        try { if (cw is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted }) cw.Stop(); } catch { }
        try { if (bw is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted }) bw.Stop(); } catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        StopLiveDiscovery();
        StopMonitoring();
    }

    void ScheduleRefresh(int delayMs)
    {
        CancellationTokenSource? prev;
        CancellationTokenSource next;
        lock (_gate)
        {
            if (_disposed) return;
            prev = _refreshDebounceCts;
            next = new CancellationTokenSource();
            _refreshDebounceCts = next;
        }
        try { prev?.Cancel(); prev?.Dispose(); } catch { }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, next.Token).ConfigureAwait(false);
                if (!next.Token.IsCancellationRequested)
                    await ScanAsync(includeNearbyBleSweep: false).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    public void AttachAncs(AppleAncsService ancs)
    {
        _ancs = ancs;
        ancs.DeviceInfoChanged += () =>
        {
            ApplyAncsMetadata();
            StateChanged?.Invoke();
            if (!ancs.IsConnected)
                ScheduleRefresh(350);
        };
    }

    public void ReportExternalChargingState(string? deviceName, bool isCharging, int? batteryPercent)
    {
        var chargingEvents = new List<(BluetoothDeviceItem Dev, bool JustStarted)>();
        var target80Events = new List<(BluetoothDeviceItem Dev, int Percent)>();
        lock (_gate)
        {
            _devices = _devices.Select(d =>
            {
                if (!d.Connected || d.Kind != "Phone") return d;
                bool nameMatch = string.IsNullOrWhiteSpace(deviceName) ||
                    d.Name.Contains(deviceName, StringComparison.OrdinalIgnoreCase) ||
                    deviceName.Contains(d.Name, StringComparison.OrdinalIgnoreCase);
                if (!nameMatch) return d;
                var pct = batteryPercent ?? d.BatteryPercent;
                if (batteryPercent.HasValue)
                    _verifiedBatteryKeys.Add(NormalizeBtKey(d.Name));
                var tel = _batteryTracker.RecordSample(d.Name, pct, isCharging, DateTime.UtcNow);
                var updated = d with
                {
                    BatteryPercent = pct,
                    IsCharging = tel.IsCharging,
                    ChargeDelta = tel.ChargeDelta,
                    IsBatteryPending = pct is null && d.IsBatteryPending,
                };
                if (tel.JustStartedCharging || tel.TickedUpWhileCharging)
                    chargingEvents.Add((updated, tel.JustStartedCharging));
                if (tel.ReachedChargeTarget && updated.BatteryPercent is int targetPct)
                    target80Events.Add((updated, targetPct));
                return updated;
            }).ToList();
        }
        foreach (var (dev, justStarted) in chargingEvents)
            DeviceChargingChanged?.Invoke(dev, justStarted);
        foreach (var (dev, targetPct) in target80Events)
            ChargeTargetReached?.Invoke(dev, targetPct);
        StateChanged?.Invoke();
    }

    void ApplyAncsMetadata()
    {
        var ancs = _ancs;
        if (ancs is null || !ancs.IsConnected) return;
        var chargingEvents = new List<(BluetoothDeviceItem Dev, bool JustStarted)>();
        var target80Events = new List<(BluetoothDeviceItem Dev, int Percent)>();
        lock (_gate)
        {
            _devices = _devices.Select(d =>
            {
                bool match = d.Kind == "Phone" && (string.IsNullOrWhiteSpace(ancs.ConnectedDeviceName) ||
                    string.Equals(NormalizeBtKey(d.Name), NormalizeBtKey(ancs.ConnectedDeviceName), StringComparison.Ordinal) ||
                    d.Name.Contains(ancs.ConnectedDeviceName, StringComparison.OrdinalIgnoreCase) ||
                    ancs.ConnectedDeviceName.Contains(d.Name, StringComparison.OrdinalIgnoreCase));
                if (!match) return d;
                var nextPct = ancs.BatteryPercent ?? d.BatteryPercent;
                if (ancs.BatteryPercent.HasValue)
                    _verifiedBatteryKeys.Add(NormalizeBtKey(d.Name));
                var tel = _batteryTracker.RecordSample(d.Name, nextPct, ancs.HardwareIsCharging, DateTime.UtcNow);
                var updated = d with
                {
                    BatteryPercent = nextPct,
                    Model = !string.IsNullOrWhiteSpace(ancs.ModelNumber) ? ancs.ModelNumber : d.Model,
                    Manufacturer = !string.IsNullOrWhiteSpace(ancs.ManufacturerName) ? ancs.ManufacturerName : d.Manufacturer,
                    Transport = string.IsNullOrWhiteSpace(d.Transport) ? "BLE · ANCS" : (d.Transport.Contains("ANCS", StringComparison.Ordinal) ? d.Transport : $"{d.Transport} · ANCS"),
                    IsCharging = tel.IsCharging,
                    ChargeDelta = tel.ChargeDelta,
                    IsBatteryPending = nextPct is null && d.IsBatteryPending,
                };
                if (tel.JustStartedCharging || tel.TickedUpWhileCharging)
                    chargingEvents.Add((updated, tel.JustStartedCharging));
                if (tel.ReachedChargeTarget && updated.BatteryPercent is int targetPct)
                    target80Events.Add((updated, targetPct));
                return updated;
            }).ToList();
        }
        foreach (var (dev, justStarted) in chargingEvents)
            DeviceChargingChanged?.Invoke(dev, justStarted);
        foreach (var (dev, targetPct) in target80Events)
            ChargeTargetReached?.Invoke(dev, targetPct);
    }

    public IReadOnlyList<BluetoothDeviceItem> Devices
    {
        get { lock (_gate) return _devices.ToArray(); }
    }

    public IReadOnlyList<BluetoothNearbyItem> NearbyDevices
    {
        get { lock (_gate) return _nearby.ToArray(); }
    }

    public bool IsScanning
    {
        get { lock (_gate) return _isScanning; }
    }

    public string StatusText
    {
        get { lock (_gate) return _statusText; }
    }

    public bool IsSystemRadioOn
    {
        get { lock (_gate) return _isSystemRadioOn; }
    }

    public Task ScanAsync(CancellationToken ct = default) => ScanAsync(includeNearbyBleSweep: false, ct);

    public async Task ScanAsync(bool includeNearbyBleSweep, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_isScanning)
            {
                _rescanPending = true;
                return;
            }
            _isScanning = true;
            _rescanPending = false;
            _statusText = "Scanning Bluetooth devices...";
        }
        StateChanged?.Invoke();

        try
        {
            bool radioOn = await CheckSystemRadioOnAsync(ct).ConfigureAwait(false);
            bool radioStateChanged;
            lock (_gate)
            {
                radioStateChanged = !_hasCheckedRadio || _isSystemRadioOn != radioOn;
                _isSystemRadioOn = radioOn;
                _hasCheckedRadio = true;
            }
            if (radioStateChanged)
                SystemRadioChanged?.Invoke(radioOn);

            if (!radioOn)
            {
                StopLiveDiscovery();
                List<BluetoothDeviceItem> lost;
                lock (_gate)
                {
                    lost = _hasInitialScan ? ComputeDisconnectedDevices(_devices, []) : [];
                    _hasInitialScan = true;
                    _devices = [];
                    _nearby = [];
                    _statusText = "System Bluetooth is Off";
                }
                foreach (var dev in lost)
                {
                    _batteryTracker.Clear(dev.Name);
                    DeviceDisconnected?.Invoke(dev);
                }
                return;
            }

            var classicSelector = BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            var bleSelector = BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            var pairedClassicSelector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var pairedBleSelector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);

            var classicTask = DeviceInformation.FindAllAsync(classicSelector).AsTask(ct);
            var bleTask = DeviceInformation.FindAllAsync(bleSelector).AsTask(ct);
            var pairedClassicTask = DeviceInformation.FindAllAsync(pairedClassicSelector).AsTask(ct);
            var pairedBleTask = DeviceInformation.FindAllAsync(pairedBleSelector).AsTask(ct);
            await Task.WhenAll(classicTask, bleTask, pairedClassicTask, pairedBleTask).ConfigureAwait(false);

            var byName = new Dictionary<string, BluetoothDeviceItem>(StringComparer.OrdinalIgnoreCase);

            async Task AddConnectedDevicesAsync(DeviceInformationCollection? list, bool isBle)
            {
                if (list is null) return;
                foreach (var dev in list)
                {
                    var rawName = dev.Name?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(rawName)) continue;
                    var clean = System.Text.RegularExpressions.Regex
                        .Replace(rawName, @"\s*Hands-Free\s*(AG)?\s*(Audio)?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                        .Trim();
                    if (string.IsNullOrWhiteSpace(clean)) clean = rawName;
                    if (System.Text.RegularExpressions.Regex.IsMatch(clean, @"^(Enumerator|Transport|Rfcomm|Protocol|Avrcp|Generic Attribute|Device Information|Adapter|Radio|Controller)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        continue;

                    string kind = InferKind(clean);
                    bool supportsCalls = kind == "Phone" ||
                        rawName.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);

                    ulong btAddr = 0;
                    int? bleBattery = null;
                    bool? bleCharging = null;
                    string transport = isBle ? "Bluetooth LE" : "Bluetooth Classic";
                    bool verifiedConnected = false;
                    try
                    {
                        if (isBle)
                        {
                            using var le = await BluetoothLEDevice.FromIdAsync(dev.Id).AsTask(ct);
                            if (le is not null && le.ConnectionStatus == BluetoothConnectionStatus.Connected)
                            {
                                verifiedConnected = true;
                                btAddr = le.BluetoothAddress;
                                var (gattPct, gattChg) = await TryReadBleBatteryAsync(le);
                                if (gattPct is int gp) bleBattery = gp;
                                if (gattChg is bool gc) bleCharging = gc;
                            }
                        }
                        else
                        {
                            using var cl = await BluetoothDevice.FromIdAsync(dev.Id).AsTask(ct);
                            if (cl is not null && cl.ConnectionStatus == BluetoothConnectionStatus.Connected)
                            {
                                verifiedConnected = true;
                                btAddr = cl.BluetoothAddress;
                            }
                        }
                    }
                    catch { }
                    if (!verifiedConnected) continue;

                    string addrText = btAddr != 0 ? FormatMac(btAddr) : "";
                    if (!byName.TryGetValue(clean, out var existing))
                    {
                        byName[clean] = new BluetoothDeviceItem(
                            dev.Id, clean, kind, supportsCalls, true,
                            BatteryPercent: bleBattery,
                            Address: addrText,
                            BluetoothAddress: btAddr,
                            Transport: transport,
                            IsCharging: bleCharging == true,
                            ChargeDelta: 0);
                    }
                    else
                    {
                        var mergedBat = isBle && bleBattery is not null
                            ? bleBattery
                            : (existing.BatteryPercent ?? bleBattery);
                        byName[clean] = existing with
                        {
                            SupportsCalls = existing.SupportsCalls || supportsCalls,
                            Kind = existing.Kind == "Device" ? kind : existing.Kind,
                            Connected = true,
                            BatteryPercent = mergedBat,
                            Address = string.IsNullOrEmpty(existing.Address) ? addrText : existing.Address,
                            BluetoothAddress = existing.BluetoothAddress != 0 ? existing.BluetoothAddress : btAddr,
                            Transport = existing.Transport.Contains(transport, StringComparison.OrdinalIgnoreCase)
                                ? existing.Transport
                                : (string.IsNullOrEmpty(existing.Transport) ? transport : $"{existing.Transport} + {transport}"),
                            IsCharging = existing.IsCharging || bleCharging == true,
                        };
                    }
                }
            }

            await AddConnectedDevicesAsync(classicTask.Result, isBle: false).ConfigureAwait(false);
            await AddConnectedDevicesAsync(bleTask.Result, isBle: true).ConfigureAwait(false);

            // Also resolve Classic MAC for paired devices matching connected phones (for PBAP sync)
            foreach (var p in pairedClassicTask.Result ?? Enumerable.Empty<DeviceInformation>())
            {
                var rawName = p.Name?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(rawName)) continue;
                var clean = System.Text.RegularExpressions.Regex
                    .Replace(rawName, @"\s*Hands-Free\s*(AG)?\s*(Audio)?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    .Trim();
                if (byName.TryGetValue(clean, out var existing) && existing.BluetoothAddress == 0)
                {
                    try
                    {
                        using var cl = await BluetoothDevice.FromIdAsync(p.Id).AsTask(ct);
                        if (cl is not null && cl.BluetoothAddress != 0)
                        {
                            byName[clean] = existing with
                            {
                                BluetoothAddress = cl.BluetoothAddress,
                                Address = FormatMac(cl.BluetoothAddress),
                            };
                        }
                    }
                    catch { }
                }
            }

            // Fill native Win32 CfgMgr32 PnP battery % ONLY when verified live or past phone initial-connect grace window
            var nativeBats = QueryNativeBluetoothBatteries();
            var nowUtc = DateTime.UtcNow;
            var prevByNorm = new Dictionary<string, BluetoothDeviceItem>(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
            {
                foreach (var prev in _devices)
                {
                    if (!prev.Connected) continue;
                    var pk = NormalizeBtKey(prev.Name);
                    if (!string.IsNullOrEmpty(pk) && !prevByNorm.ContainsKey(pk))
                        prevByNorm[pk] = prev;
                }
            }
            var ancsSnap = _ancs;
            foreach (var key in byName.Keys.ToList())
            {
                var existing = byName[key];
                if (!existing.Connected) continue;
                var nKey = NormalizeBtKey(existing.Name);
                bool matchesAncs = ancsSnap is { IsConnected: true } && MatchesAncs(existing, ancsSnap);
                int? liveGattBat = (matchesAncs ? ancsSnap!.BatteryPercent : null) ?? existing.BatteryPercent;
                DateTime sinceUtc;
                bool wasVerified;
                lock (_gate)
                {
                    if (liveGattBat.HasValue)
                        _verifiedBatteryKeys.Add(nKey);
                    else
                        _verifiedBatteryKeys.Remove(nKey);
                    if (!_connectedSinceUtc.TryGetValue(nKey, out sinceUtc))
                    {
                        sinceUtc = nowUtc;
                        _connectedSinceUtc[nKey] = sinceUtc;
                    }
                    wasVerified = _verifiedBatteryKeys.Contains(nKey);
                }
                prevByNorm.TryGetValue(nKey, out var prevDev);
                nativeBats.TryGetValue(nKey, out var nb);
                var resolved = ResolvePhoneBatteryReading(
                    existing.Kind,
                    liveGattPercent: liveGattBat,
                    existingPercent: prevDev?.BatteryPercent,
                    wasVerified: wasVerified,
                    pnpFallbackPercent: nb.Pct,
                    connectedSinceUtc: sinceUtc,
                    utcNow: nowUtc);
                bool? effectiveChg = matchesAncs && ancsSnap!.HardwareIsCharging is bool ancsChg
                    ? ancsChg
                    : (existing.IsCharging ? true : (!resolved.IsPending ? nb.Chg : null));
                var tel = _batteryTracker.RecordSample(existing.Name, resolved.BatteryPercent, effectiveChg, nowUtc);
                byName[key] = existing with
                {
                    BatteryPercent = resolved.BatteryPercent,
                    IsCharging = !resolved.IsPending && (tel.IsCharging || existing.IsCharging),
                    ChargeDelta = Math.Max(existing.ChargeDelta, tel.ChargeDelta),
                    IsBatteryPending = resolved.IsPending,
                };
            }

            var parsed = byName.Values
                .OrderByDescending(d => d.Kind == "Phone")
                .ThenByDescending(d => d.SupportsCalls)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Build paired lookup map ONLY to recognize live over-the-air frames from known paired devices.
            // Never list offline cached Windows paired devices as "Nearby".
            var pairedByAddr = new Dictionary<ulong, (string Id, string Name, bool IsBle)>();
            foreach (var p in (pairedClassicTask.Result ?? Enumerable.Empty<DeviceInformation>())
                .Concat(pairedBleTask.Result ?? Enumerable.Empty<DeviceInformation>()))
            {
                var n = p.Name?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(n) || byName.ContainsKey(n)) continue;
                bool pIsBle = p.Id.Contains("BluetoothLE", StringComparison.OrdinalIgnoreCase);
                try
                {
                    ulong addr = 0;
                    if (pIsBle)
                    {
                        using var le = await BluetoothLEDevice.FromIdAsync(p.Id).AsTask(ct);
                        if (le is not null) addr = le.BluetoothAddress;
                    }
                    else
                    {
                        using var cl = await BluetoothDevice.FromIdAsync(p.Id).AsTask(ct);
                        if (cl is not null) addr = cl.BluetoothAddress;
                    }
                    if (addr != 0 && !pairedByAddr.ContainsKey(addr))
                        pairedByAddr[addr] = (p.Id, n, pIsBle);
                }
                catch { }
            }

            List<BluetoothDeviceItem> disconnected = [];
            List<BluetoothDeviceItem> connected = [];
            List<BluetoothNearbyItem> initialFilteredNearby;
            lock (_gate)
            {
                if (_hasInitialScan)
                {
                    disconnected = ComputeDisconnectedDevices(_devices, parsed);
                    connected = ComputeConnectedDevices(_devices, parsed);
                }
                _hasInitialScan = true;
                _devices = parsed;
                // Retain only live nearby items not yet connected unless a fresh live sweep is starting now
                initialFilteredNearby = includeNearbyBleSweep
                    ? []
                    : _nearby.Where(n => !byName.ContainsKey(n.Name)).ToList();
                _nearby = initialFilteredNearby;
                _statusText = parsed.Count == 0
                    ? (includeNearbyBleSweep ? "Scanning nearby Bluetooth…" : (initialFilteredNearby.Count > 0 ? $"No connected device · {initialFilteredNearby.Count} live" : "No connected Bluetooth devices"))
                    : $"{parsed.Count} connected device{(parsed.Count == 1 ? "" : "s")}";
            }
            ApplyAncsMetadata();
            foreach (var dev in disconnected)
            {
                _batteryTracker.Clear(dev.Name);
                var dk = NormalizeBtKey(dev.Name);
                lock (_gate)
                {
                    _connectedSinceUtc.Remove(dk);
                    _verifiedBatteryKeys.Remove(dk);
                }
                DeviceDisconnected?.Invoke(dev);
            }
            foreach (var dev in connected)
                DeviceConnected?.Invoke(dev);

            if (includeNearbyBleSweep)
            {
                StopLiveDiscovery();
                CancellationTokenSource liveCts;
                lock (_gate)
                {
                    liveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _liveDiscoveryCts = liveCts;
                }
                ExclusiveDiscoveryChanged?.Invoke(true);
                StateChanged?.Invoke();
                try
                {
                    await RunLiveDiscoveryAsync(
                        pairedByAddr,
                        new HashSet<string>(byName.Keys, StringComparer.OrdinalIgnoreCase),
                        liveList =>
                        {
                            lock (_gate)
                            {
                                _nearby = liveList;
                                _statusText = parsed.Count == 0
                                    ? (liveList.Count > 0 ? $"Scanning live · {liveList.Count} found" : "Scanning nearby Bluetooth…")
                                    : $"{parsed.Count} connected · {liveList.Count} nearby";
                            }
                            StateChanged?.Invoke();
                        },
                        liveCts.Token).ConfigureAwait(false);
                }
                finally
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_liveDiscoveryCts, liveCts))
                            _liveDiscoveryCts = null;
                        _statusText = _devices.Count == 0
                            ? (_nearby.Count > 0 ? $"No connected device · {_nearby.Count} live" : "No active nearby devices found")
                            : $"{_devices.Count} connected device{(_devices.Count == 1 ? "" : "s")}";
                    }
                    try { liveCts.Dispose(); } catch { }
                    ExclusiveDiscoveryChanged?.Invoke(false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            lock (_gate) _statusText = $"Bluetooth error: {ex.Message}";
        }
        finally
        {
            bool rerun;
            lock (_gate)
            {
                _isScanning = false;
                rerun = _rescanPending;
                _rescanPending = false;
            }
            StateChanged?.Invoke();
            if (rerun)
                ScheduleRefresh(120);
        }
    }

    static bool MatchesDevice(BluetoothDeviceItem a, BluetoothDeviceItem b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) ||
        (a.BluetoothAddress != 0 && a.BluetoothAddress == b.BluetoothAddress);

    public static List<BluetoothDeviceItem> ComputeDisconnectedDevices(
        IReadOnlyList<BluetoothDeviceItem> previous,
        IReadOnlyList<BluetoothDeviceItem> current)
    {
        var list = new List<BluetoothDeviceItem>();
        foreach (var prev in previous)
        {
            if (!prev.Connected) continue;
            if (!current.Any(cur => cur.Connected && MatchesDevice(prev, cur)))
                list.Add(prev);
        }
        return list;
    }

    public static List<BluetoothDeviceItem> ComputeConnectedDevices(
        IReadOnlyList<BluetoothDeviceItem> previous,
        IReadOnlyList<BluetoothDeviceItem> current)
    {
        var list = new List<BluetoothDeviceItem>();
        foreach (var cur in current)
        {
            if (!cur.Connected) continue;
            if (!previous.Any(prev => prev.Connected && MatchesDevice(prev, cur)))
                list.Add(cur);
        }
        return list;
    }

    static string FormatMac(ulong addr) =>
        $"{(addr >> 40) & 0xFF:X2}:{(addr >> 32) & 0xFF:X2}:{(addr >> 24) & 0xFF:X2}:{(addr >> 16) & 0xFF:X2}:{(addr >> 8) & 0xFF:X2}:{addr & 0xFF:X2}";

    public static (int? BatteryPercent, bool IsPending, bool VerifiedNow) ResolvePhoneBatteryReading(
        string kind,
        int? liveGattPercent,
        int? existingPercent,
        bool wasVerified,
        int? pnpFallbackPercent,
        DateTime connectedSinceUtc,
        DateTime utcNow)
    {
        if (liveGattPercent is int live)
            return (live, false, true);
        if (wasVerified && existingPercent is int ex)
            return (ex, false, true);
        if (string.Equals(kind, "Phone", StringComparison.OrdinalIgnoreCase))
        {
            if ((utcNow - connectedSinceUtc) < PhonePnpBatteryGrace)
                return (null, true, false);
            if (pnpFallbackPercent is int pnp)
                return (pnp, false, false);
            return (null, false, false);
        }
        return (pnpFallbackPercent ?? existingPercent, false, false);
    }

    static async Task<(int? Percent, bool? IsCharging)> TryReadBleBatteryAsync(BluetoothLEDevice le)
    {
        int? pct = null;
        bool? chg = null;
        try
        {
            var svcRes = await le.GetGattServicesForUuidAsync(AncsProtocol.BatteryServiceUuid, BluetoothCacheMode.Uncached);
            using var batSvc = svcRes.Services.FirstOrDefault() ??
                (svcRes.Status == GattCommunicationStatus.Success
                    ? (await le.GetGattServicesAsync(BluetoothCacheMode.Cached)).Services.FirstOrDefault(s => s.Uuid == AncsProtocol.BatteryServiceUuid)
                    : null);
            if (batSvc is null) return (null, null);

            var charRes = await batSvc.GetCharacteristicsForUuidAsync(AncsProtocol.BatteryLevelUuid, BluetoothCacheMode.Uncached);
            if (charRes.Status == GattCommunicationStatus.Success && charRes.Characteristics.Count > 0)
            {
                var val = await charRes.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
                if (val.Status == GattCommunicationStatus.Success && val.Value is { Length: > 0 })
                {
                    int rawPct = val.Value.ToArray()[0];
                    if (rawPct is >= 0 and <= 100) pct = rawPct;
                }
            }
            var psRes = await batSvc.GetCharacteristicsForUuidAsync(AncsProtocol.BatteryPowerStateUuid, BluetoothCacheMode.Uncached);
            if (psRes.Status == GattCommunicationStatus.Success && psRes.Characteristics.Count > 0)
            {
                var psVal = await psRes.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
                if (psVal.Status == GattCommunicationStatus.Success && psVal.Value is { Length: > 0 })
                    chg = AppleAncsService.ParseBatteryPowerStateCharging(psVal.Value.ToArray()[0]);
            }
            if (chg is null)
            {
                var blsRes = await batSvc.GetCharacteristicsForUuidAsync(AncsProtocol.BatteryLevelStatusUuid, BluetoothCacheMode.Uncached);
                if (blsRes.Status == GattCommunicationStatus.Success && blsRes.Characteristics.Count > 0)
                {
                    var blsVal = await blsRes.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
                    if (blsVal.Status == GattCommunicationStatus.Success && blsVal.Value is { Length: >= 3 })
                        chg = AppleAncsService.ParseBatteryLevelStatusCharging(blsVal.Value.ToArray());
                }
            }
        }
        catch { }
        return (pct, chg);
    }

    static string CleanBluetoothName(string rawName)
    {
        var clean = Regex.Replace(rawName, @"\s*Hands-Free\s*(AG)?\s*(Audio)?", "", RegexOptions.IgnoreCase).Trim();
        return string.IsNullOrWhiteSpace(clean) ? rawName.Trim() : clean;
    }

    public static string NormalizeBtKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        return CleanBluetoothName(name)
            .Replace('\u2019', '\'')
            .Replace('\u2018', '\'')
            .Replace('\uFF07', '\'')
            .Trim();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNode(out uint pdnDevInst, string pDeviceID, int ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_DevNode_Property(
        uint dnDevInst,
        ref DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte[] PropertyBuffer,
        ref uint PropertyBufferSize,
        int ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_List_Size(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_List(string? pszFilter, char[] Buffer, uint BufferLen, uint ulFlags);

    /// <summary>
    /// Reads live Windows Bluetooth PnP battery properties directly from cfgmgr32 devnodes
    /// ({104EA319-6EE2-4701-BD47-8DDBF425BBE5} pid 2 &amp; 10), which WinRT AEP queries omit.
    /// </summary>
    public static IReadOnlyDictionary<string, (int? Pct, bool? Chg)> QueryNativeBluetoothBatteries()
    {
        var map = new Dictionary<string, (int? Pct, bool? Chg, int Rank)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const uint CmGetIdListFilterPresent = 0x00000100;
            if (CM_Get_Device_ID_List_Size(out uint len, null, CmGetIdListFilterPresent) != 0 || len == 0)
                return new Dictionary<string, (int? Pct, bool? Chg)>(StringComparer.OrdinalIgnoreCase);

            var buf = new char[len];
            if (CM_Get_Device_ID_List(null, buf, len, CmGetIdListFilterPresent) != 0)
                return new Dictionary<string, (int? Pct, bool? Chg)>(StringComparer.OrdinalIgnoreCase);

            var batKey = new DEVPROPKEY { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };
            var chgKey = new DEVPROPKEY { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 10 };
            var nameKey = new DEVPROPKEY { fmtid = new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), pid = 10 };

            var valBuf = new byte[16];
            var nameBuf = new byte[512];

            foreach (var id in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!id.StartsWith("BTH", StringComparison.OrdinalIgnoreCase)) continue;
                if (CM_Locate_DevNode(out uint dn, id, 0) != 0) continue;

                int? pct = null;
                uint type;
                uint sz = (uint)valBuf.Length;
                if (CM_Get_DevNode_Property(dn, ref batKey, out type, valBuf, ref sz, 0) == 0 && sz > 0)
                {
                    int raw = sz >= 4 && type is 7 or 6 ? BitConverter.ToInt32(valBuf, 0) : valBuf[0];
                    if (raw is >= 0 and <= 100)
                        pct = raw;
                }

                bool? chg = null;
                sz = (uint)valBuf.Length;
                if (CM_Get_DevNode_Property(dn, ref chgKey, out type, valBuf, ref sz, 0) == 0 && sz > 0)
                    chg = valBuf[0] != 0;

                if (pct is null && chg is null) continue;

                uint nType;
                uint nSz = (uint)nameBuf.Length;
                if (CM_Get_DevNode_Property(dn, ref nameKey, out nType, nameBuf, ref nSz, 0) != 0 || nSz == 0) continue;
                var rawName = Encoding.Unicode.GetString(nameBuf, 0, (int)nSz).TrimEnd('\0');
                var key = NormalizeBtKey(rawName);
                if (string.IsNullOrWhiteSpace(key)) continue;

                // Prefer direct BLE Battery Service devnodes (0x180F) > generic BLE > Classic HFP 10%-quantized PnP.
                int rank = id.Contains("0000180f", StringComparison.OrdinalIgnoreCase) ? 3
                         : id.StartsWith("BTHLE", StringComparison.OrdinalIgnoreCase) ? 2
                         : 1;
                if (!map.TryGetValue(key, out var existing))
                    map[key] = (pct, chg, rank);
                else if (rank > existing.Rank)
                    map[key] = (pct ?? existing.Pct, chg ?? existing.Chg, rank);
                else if (rank == existing.Rank)
                    map[key] = (existing.Pct ?? pct, existing.Chg ?? chg, rank);
                else if (existing.Chg is null && chg is not null)
                    map[key] = (existing.Pct, chg, existing.Rank);
            }
        }
        catch { }
        return map.ToDictionary(k => k.Key, v => (v.Value.Pct, v.Value.Chg), StringComparer.OrdinalIgnoreCase);
    }

    static bool MatchesAncs(BluetoothDeviceItem d, AppleAncsService ancs) =>
        (d.BluetoothAddress != 0 && ancs.ConnectedBluetoothAddress != 0 && d.BluetoothAddress == ancs.ConnectedBluetoothAddress) ||
        string.IsNullOrWhiteSpace(ancs.ConnectedDeviceName) ||
        string.Equals(NormalizeBtKey(d.Name), NormalizeBtKey(ancs.ConnectedDeviceName), StringComparison.Ordinal) ||
        d.Name.Contains(ancs.ConnectedDeviceName, StringComparison.OrdinalIgnoreCase) ||
        ancs.ConnectedDeviceName.Contains(d.Name, StringComparison.OrdinalIgnoreCase);

    async Task PollConnectedBatteryPnpLoopAsync(CancellationToken ct)
    {
        var lastDirectBlePollUtc = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var lastDirectBleReading = new Dictionary<string, (int? Pct, bool? Chg, DateTime ReadUtc)>(StringComparer.OrdinalIgnoreCase);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;

                List<BluetoothDeviceItem> snapshotDevs;
                bool scanning;
                lock (_gate)
                {
                    snapshotDevs = _devices.Where(d => d.Connected).ToList();
                    scanning = _isScanning;
                }
                if (snapshotDevs.Count == 0 || scanning) continue;

                var ancs = _ancs;
                bool ancsLive = ancs is { IsConnected: true };
                var pollUtc = DateTime.UtcNow;

                // When ANCS isn't supplying live battery (e.g. Android BLE phone or ANCS reconnect), query uncached BLE GATT every 5s.
                foreach (var d in snapshotDevs)
                {
                    var nKey = NormalizeBtKey(d.Name);
                    bool ancsServing = ancsLive && d.Kind == "Phone" && MatchesAncs(d, ancs!) && ancs!.BatteryPercent.HasValue;
                    if (ancsServing)
                    {
                        lastDirectBleReading.Remove(nKey);
                        continue;
                    }
                    bool hasBleTarget = d.Id.Contains("BluetoothLE", StringComparison.OrdinalIgnoreCase) || d.BluetoothAddress != 0;
                    if (!hasBleTarget) continue;
                    if (lastDirectBlePollUtc.TryGetValue(nKey, out var lastT) && (pollUtc - lastT).TotalSeconds < 5)
                        continue;
                    lastDirectBlePollUtc[nKey] = pollUtc;
                    try
                    {
                        using var le = d.Id.Contains("BluetoothLE", StringComparison.OrdinalIgnoreCase)
                            ? await BluetoothLEDevice.FromIdAsync(d.Id).AsTask(ct).ConfigureAwait(false)
                            : await BluetoothLEDevice.FromBluetoothAddressAsync(d.BluetoothAddress).AsTask(ct).ConfigureAwait(false);
                        if (le is not null && le.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        {
                            var (pct, chg) = await TryReadBleBatteryAsync(le).ConfigureAwait(false);
                            if (pct.HasValue || chg.HasValue)
                                lastDirectBleReading[nKey] = (pct, chg, DateTime.UtcNow);
                        }
                    }
                    catch { }
                }

                var updates = QueryNativeBluetoothBatteries();
                bool anyChanged = false;
                var chargingEvents = new List<(BluetoothDeviceItem Dev, bool JustStarted)>();
                var target80Events = new List<(BluetoothDeviceItem Dev, int Percent)>();
                var nowUtc = DateTime.UtcNow;
                lock (_gate)
                {
                    for (int i = 0; i < _devices.Count; i++)
                    {
                        var d = _devices[i];
                        if (!d.Connected) continue;
                        var nKey = NormalizeBtKey(d.Name);
                        updates.TryGetValue(nKey, out var u);
                        bool matchesAncs = ancsLive && d.Kind == "Phone" && MatchesAncs(d, ancs!);

                        int? liveAncsPct = matchesAncs ? ancs!.BatteryPercent : null;
                        bool? directBleChg = null;
                        int? directBlePct = null;
                        if (lastDirectBleReading.TryGetValue(nKey, out var direct) && (nowUtc - direct.ReadUtc).TotalSeconds <= 15)
                        {
                            directBlePct = direct.Pct;
                            directBleChg = direct.Chg;
                        }

                        // Live BLE GATT Battery Service (ANCS or direct 0x2A19) is authoritative over Windows Classic HFP PnP.
                        int? liveGattPct = liveAncsPct ?? directBlePct;
                        bool hasLiveGattSource = (matchesAncs && ancsLive) || directBlePct.HasValue;
                        if (liveGattPct.HasValue)
                            _verifiedBatteryKeys.Add(nKey);
                        else if (!hasLiveGattSource)
                            _verifiedBatteryKeys.Remove(nKey);

                        if (!_connectedSinceUtc.TryGetValue(nKey, out var sinceUtc))
                        {
                            sinceUtc = nowUtc;
                            _connectedSinceUtc[nKey] = sinceUtc;
                        }
                        bool wasVerified = _verifiedBatteryKeys.Contains(nKey) && hasLiveGattSource;
                        var resolved = ResolvePhoneBatteryReading(
                            d.Kind,
                            liveGattPercent: liveGattPct,
                            existingPercent: d.BatteryPercent,
                            wasVerified: wasVerified,
                            pnpFallbackPercent: u.Pct,
                            connectedSinceUtc: sinceUtc,
                            utcNow: nowUtc);

                        int? nextPct = resolved.BatteryPercent;
                        bool? nextChg = matchesAncs && ancs!.HardwareIsCharging is bool ancsChg
                            ? ancsChg
                            : (directBleChg ?? (resolved.IsPending ? null : u.Chg));
                        if (nextPct is null && nextChg is null && !d.IsCharging && resolved.IsPending == d.IsBatteryPending) continue;
                        var tel = _batteryTracker.RecordSample(d.Name, nextPct, nextChg, nowUtc);
                        if (nextPct != d.BatteryPercent || tel.IsCharging != d.IsCharging ||
                            tel.ChargeDelta != d.ChargeDelta || resolved.IsPending != d.IsBatteryPending)
                        {
                            var updated = d with
                            {
                                BatteryPercent = nextPct,
                                IsCharging = !resolved.IsPending && tel.IsCharging,
                                ChargeDelta = tel.ChargeDelta,
                                IsBatteryPending = resolved.IsPending,
                            };
                            _devices[i] = updated;
                            anyChanged = true;
                            if (tel.JustStartedCharging || tel.TickedUpWhileCharging)
                                chargingEvents.Add((updated, tel.JustStartedCharging));
                            if (!resolved.IsPending && tel.ReachedChargeTarget && updated.BatteryPercent is int targetPct)
                                target80Events.Add((updated, targetPct));
                        }
                    }
                }

                foreach (var (dev, justStarted) in chargingEvents)
                    DeviceChargingChanged?.Invoke(dev, justStarted);
                foreach (var (dev, targetPct) in target80Events)
                    ChargeTargetReached?.Invoke(dev, targetPct);
                if (anyChanged)
                    StateChanged?.Invoke();
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    static async Task RunLiveDiscoveryAsync(
        IReadOnlyDictionary<ulong, (string Id, string Name, bool IsBle)> pairedByAddr,
        IReadOnlySet<string> connectedNames,
        Action<List<BluetoothNearbyItem>> onPublish,
        CancellationToken ct)
    {
        var liveGate = new object();
        var liveByKey = new Dictionary<string, BluetoothNearbyItem>(StringComparer.OrdinalIgnoreCase);
        var aepCache = new Dictionary<string, AepSeenMeta>(StringComparer.Ordinal);
        bool dirty = false;

        void UpsertLive(string key, BluetoothNearbyItem candidate, bool preserveAepId = false)
        {
            if (string.IsNullOrWhiteSpace(candidate.Name) || connectedNames.Contains(candidate.Name))
                return;
            if (Regex.IsMatch(candidate.Name, @"^(Enumerator|Transport|Rfcomm|Protocol|Avrcp|Generic Attribute|Device Information|Adapter|Radio|Controller)$", RegexOptions.IgnoreCase))
                return;
            lock (liveGate)
            {
                if (liveByKey.TryGetValue(key, out var cur))
                {
                    var bestId = preserveAepId && IsFullDeviceId(cur.Id) ? cur.Id :
                                 (!IsFullDeviceId(candidate.Id) && IsFullDeviceId(cur.Id) ? cur.Id : candidate.Id);
                    var bestAddr = candidate.BluetoothAddress != 0 ? candidate.BluetoothAddress : cur.BluetoothAddress;
                    var next = candidate with
                    {
                        Id = bestId,
                        BluetoothAddress = bestAddr,
                        IsPaired = candidate.IsPaired || cur.IsPaired,
                        SignalDbm = candidate.SignalDbm != -70 ? candidate.SignalDbm : cur.SignalDbm,
                    };
                    if (!next.Equals(cur))
                    {
                        liveByKey[key] = next;
                        dirty = true;
                    }
                }
                else
                {
                    liveByKey[key] = candidate;
                    dirty = true;
                }
            }
        }

        List<BluetoothNearbyItem> SnapshotSorted()
        {
            lock (liveGate)
            {
                dirty = false;
                return liveByKey.Values
                    .OrderByDescending(n => n.SignalDbm)
                    .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(16)
                    .ToList();
            }
        }

        BluetoothLEAdvertisementWatcher? bleAdv = null;
        DeviceWatcher? aepWatcher = null;

        try
        {
            // 1. Active BLE Advertisement Watcher (real RSSI & immediate physical RF presence)
            try
            {
                bleAdv = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
                bleAdv.Received += (_, args) =>
                {
                    if (ct.IsCancellationRequested || !IsLiveSignalStrength(args.RawSignalStrengthInDBm)) return;
                    if (pairedByAddr.TryGetValue(args.BluetoothAddress, out var paired))
                    {
                        UpsertLive(paired.Name, new BluetoothNearbyItem(
                            paired.Id, paired.Name, InferKind(paired.Name),
                            args.RawSignalStrengthInDBm, IsPaired: true,
                            BluetoothAddress: args.BluetoothAddress, IsBle: paired.IsBle), preserveAepId: true);
                        return;
                    }
                    var name = args.Advertisement?.LocalName?.Trim();
                    if (string.IsNullOrWhiteSpace(name)) return;
                    UpsertLive(name, new BluetoothNearbyItem(
                        args.BluetoothAddress.ToString("X12"), name, InferKind(name),
                        args.RawSignalStrengthInDBm, IsPaired: false,
                        BluetoothAddress: args.BluetoothAddress, IsBle: true), preserveAepId: true);
                };
                bleAdv.Start();
            }
            catch { }

            // 2. WinRT AssociationEndpoint Watcher (strictly UNPAIRED live Inquiry + BLE scan, never stored paired cache)
            try
            {
                const string aepFilter =
                    "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" OR " +
                    "System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\") AND " +
                    "System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#False";
                string[] props =
                [
                    "System.Devices.Aep.DeviceAddress",
                    "System.Devices.Aep.IsPaired",
                    "System.Devices.Aep.CanPair",
                    "System.Devices.Aep.SignalStrength",
                    "System.Devices.Aep.ProtocolId",
                    "System.Devices.Aep.IsPresent",
                ];
                aepWatcher = DeviceInformation.CreateWatcher(aepFilter, props, DeviceInformationKind.AssociationEndpoint);

                void ProcessAep(string id, string? name, IReadOnlyDictionary<string, object> p, bool isUpdate)
                {
                    AepSeenMeta meta;
                    lock (liveGate)
                    {
                        aepCache.TryGetValue(id, out var existing);
                        meta = MergeAepMeta(existing, name, p);
                        aepCache[id] = meta;
                    }
                    if (string.IsNullOrWhiteSpace(meta.Name) || meta.IsPaired) return;
                    // Reject Windows sentinel RSSI values (0 dBm, -128 dBm) from cached endpoints
                    if (meta.SignalDbm is int rawRssi && !IsLiveSignalStrength(rawRssi)) return;
                    if (!meta.CanPair && !IsLiveSignalStrength(meta.SignalDbm)) return;

                    int rssi = IsLiveSignalStrength(meta.SignalDbm) ? meta.SignalDbm!.Value : (meta.IsBle ? -66 : -62);
                    UpsertLive(meta.Name, new BluetoothNearbyItem(
                        id, meta.Name, InferKind(meta.Name), rssi, IsPaired: false, meta.Address, meta.IsBle));
                }

                aepWatcher.Added += (_, dev) =>
                {
                    if (!ct.IsCancellationRequested) ProcessAep(dev.Id, dev.Name, dev.Properties, isUpdate: false);
                };
                aepWatcher.Updated += (watcherSender, upd) =>
                {
                    if (ct.IsCancellationRequested) return;
                    string? updatedName = null;
                    lock (liveGate)
                    {
                        if (!aepCache.TryGetValue(upd.Id, out var prev) || string.IsNullOrWhiteSpace(prev.Name))
                        {
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    var refreshed = await DeviceInformation.CreateFromIdAsync(upd.Id).AsTask(ct).ConfigureAwait(false);
                                    if (refreshed is not null)
                                        ProcessAep(refreshed.Id, refreshed.Name, refreshed.Properties, isUpdate: true);
                                }
                                catch { }
                            }, ct);
                            return;
                        }
                        updatedName = prev.Name;
                    }
                    ProcessAep(upd.Id, updatedName, upd.Properties, isUpdate: true);
                };
                aepWatcher.Removed += (_, upd) =>
                {
                    lock (liveGate)
                    {
                        if (aepCache.Remove(upd.Id, out var removed) && !removed.IsPaired && !string.IsNullOrWhiteSpace(removed.Name))
                        {
                            if (liveByKey.Remove(removed.Name))
                                dirty = true;
                        }
                    }
                };
                aepWatcher.Start();
            }
            catch { }

            // 3. Win32 Active Classic BR/EDR HCI Inquiry (discovers phones/headsets in pairing mode immediately)
            var inquiryTask = Task.Run(() =>
            {
                RunClassicInquiry(
                    item => UpsertLive(item.Name, item),
                    ct);
            }, ct);

            // Stream live discoveries every ~320ms for up to 10 seconds (or until stopped/connected)
            for (int tick = 0; tick < 32 && !ct.IsCancellationRequested; tick++)
            {
                await Task.Delay(320, ct).ConfigureAwait(false);
                bool shouldPublish;
                lock (liveGate) shouldPublish = dirty;
                if (shouldPublish)
                    onPublish(SnapshotSorted());
            }
            try { await inquiryTask.ConfigureAwait(false); } catch { }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { bleAdv?.Stop(); } catch { }
            try { if (aepWatcher is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted }) aepWatcher.Stop(); } catch { }
        }
    }

    public static bool IsLiveSignalStrength(int? rssi) => rssi is >= -112 and <= -5;

    static bool IsFullDeviceId(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        (id.StartsWith("Bluetooth", StringComparison.OrdinalIgnoreCase) || id.Contains("#", StringComparison.Ordinal));

    readonly record struct AepSeenMeta(
        string Name,
        ulong Address,
        bool IsPaired,
        bool CanPair,
        int? SignalDbm,
        bool? IsPresent,
        bool IsBle);

    static AepSeenMeta MergeAepMeta(AepSeenMeta prev, string? name, IReadOnlyDictionary<string, object> props)
    {
        var nextName = !string.IsNullOrWhiteSpace(name) ? name.Trim() : prev.Name;
        var addr = prev.Address;
        if (props.TryGetValue("System.Devices.Aep.DeviceAddress", out var aObj) && aObj is string addrStr)
            addr = ParseMacString(addrStr);
        bool isPaired = props.TryGetValue("System.Devices.Aep.IsPaired", out var pObj) && pObj is bool pb ? pb : prev.IsPaired;
        bool canPair = props.TryGetValue("System.Devices.Aep.CanPair", out var cObj) && cObj is bool cb ? cb : prev.CanPair;
        int? rssi = prev.SignalDbm;
        if (props.TryGetValue("System.Devices.Aep.SignalStrength", out var sObj))
        {
            if (sObj is int si) rssi = si;
            else if (sObj is sbyte sb) rssi = sb;
        }
        bool? isPresent = props.TryGetValue("System.Devices.Aep.IsPresent", out var prObj) && prObj is bool prb ? prb : prev.IsPresent;
        bool isBle = prev.IsBle;
        if (props.TryGetValue("System.Devices.Aep.ProtocolId", out var protoObj) && protoObj is Guid pg)
            isBle = pg == new Guid("bb7bb05e-5972-42b5-94fc-76eaa7084d49");
        return new AepSeenMeta(nextName, addr, isPaired, canPair, rssi, isPresent, isBle);
    }

    static ulong ParseMacString(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return 0;
        var hex = Regex.Replace(mac, "[^0-9A-Fa-f]", "");
        return ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : 0;
    }

    static void RunClassicInquiry(Action<BluetoothNearbyItem> onFound, CancellationToken ct)
    {
        try
        {
            var search = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = 0, // Do NOT return offline paired devices
                fReturnRemembered = 0,    // Do NOT return Windows cache
                fReturnUnknown = 1,       // ONLY live discoverable devices over the air
                fReturnConnected = 0,
                fIssueInquiry = 1,        // Trigger active HCI BR/EDR inquiry now
                cTimeoutMultiplier = 3,   // ~3.84s active RF inquiry window
                hRadio = IntPtr.Zero,
            };
            var info = new BluetoothPairingService.BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<BluetoothPairingService.BLUETOOTH_DEVICE_INFO>(),
            };
            IntPtr hFind = BluetoothFindFirstDevice(ref search, ref info);
            if (hFind == IntPtr.Zero) return;
            try
            {
                do
                {
                    if (ct.IsCancellationRequested) break;
                    var name = info.szName?.Trim();
                    if (!string.IsNullOrWhiteSpace(name) && info.Address != 0)
                    {
                        var kind = InferKindFromCod(info.ulClassofDevice, name);
                        onFound(new BluetoothNearbyItem(
                            info.Address.ToString("X12"),
                            name,
                            kind,
                            -60,
                            IsPaired: false,
                            BluetoothAddress: info.Address,
                            IsBle: false));
                    }
                    info = new BluetoothPairingService.BLUETOOTH_DEVICE_INFO
                    {
                        dwSize = (uint)Marshal.SizeOf<BluetoothPairingService.BLUETOOTH_DEVICE_INFO>(),
                    };
                }
                while (BluetoothFindNextDevice(hFind, ref info));
            }
            finally
            {
                BluetoothFindDeviceClose(hFind);
            }
        }
        catch { }
    }

    static string InferKindFromCod(uint cod, string name)
    {
        uint major = (cod >> 8) & 0x1F;
        if (major == 0x02) return "Phone";
        if (major == 0x04) return "Audio";
        return InferKind(name);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        public int fReturnAuthenticated;
        public int fReturnRemembered;
        public int fReturnUnknown;
        public int fReturnConnected;
        public int fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    public static int NativeSearchParamsStructSize => Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>();

    [DllImport("bthprops.cpl", SetLastError = true)]
    static extern IntPtr BluetoothFindFirstDevice(
        ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp,
        ref BluetoothPairingService.BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("bthprops.cpl", SetLastError = true)]
    static extern bool BluetoothFindNextDevice(
        IntPtr hFind,
        ref BluetoothPairingService.BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("bthprops.cpl", SetLastError = true)]
    static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    static string InferKind(string name)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"iPhone|Pixel|Galaxy|Redmi|Xiaomi|OnePlus|realme|OPPO|vivo|Huawei|Phone|Android|Nothing|Moto|POCO", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "Phone";
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"AirPods|Buds|Head|Speaker|Bass|WH-|WF-|Sound|Ear", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "Audio";
        return "Device";
    }

    public static List<BluetoothDeviceItem> ParseDeviceListJson(string? json)
    {
        var result = new List<BluetoothDeviceItem>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        var trimmed = json.Trim();
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                    if (ReadOne(el) is { } item) result.Add(item);
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (ReadOne(doc.RootElement) is { } item) result.Add(item);
            }
        }
        catch { }
        return result.OrderByDescending(d => d.SupportsCalls).ThenByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();

        static BluetoothDeviceItem? ReadOne(JsonElement el)
        {
            var id = el.TryGetProperty("id", out var idP) ? idP.GetString() ?? "" : "";
            var name = el.TryGetProperty("name", out var nP) ? nP.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(name)) return null;
            var kind = el.TryGetProperty("kind", out var kP) ? kP.GetString() ?? "Device" : "Device";
            bool calls = el.TryGetProperty("supportsCalls", out var cP) && cP.ValueKind == JsonValueKind.True;
            bool conn = el.TryGetProperty("connected", out var oP) && oP.ValueKind == JsonValueKind.True;
            return new BluetoothDeviceItem(string.IsNullOrEmpty(id) ? name : id, name, kind, calls, conn);
        }
    }

    public static bool OpenBluetoothFileTransfer()
    {
        try
        {
            var fsquirt = Path.Combine(Environment.SystemDirectory, "fsquirt.exe");
            if (!File.Exists(fsquirt)) return false;
            Process.Start(new ProcessStartInfo(fsquirt, "-send") { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public readonly record struct MobileBatteryTelemetryResult(
    bool IsCharging,
    int ChargeDelta,
    bool JustStartedCharging,
    bool TickedUpWhileCharging,
    bool ReachedChargeTarget = false);

/// <summary>
/// Tracks live connected mobile battery readings and detects active charging either from explicit
/// GATT/PnP charging bits or live upward percentage progression.
/// </summary>
public sealed class MobileBatteryTracker
{
    public const int ChargeTargetAlertPercent = 80;

    sealed class Entry
    {
        public int? LastPercent;
        public int? LowWatermark;
        public int? ChargeBaseline;
        public bool IsCharging;
        public bool Target80Alerted;
        public DateTime LastRiseUtc;
    }

    readonly object _gate = new();
    readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public MobileBatteryTelemetryResult RecordSample(string deviceName, int? percent, bool? hardwareCharging, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(deviceName) || (percent is null && hardwareCharging is null))
            return default;

        lock (_gate)
        {
            if (!_entries.TryGetValue(deviceName, out var e))
            {
                e = new Entry { LowWatermark = percent };
                _entries[deviceName] = e;
            }

            bool wasCharging = e.IsCharging;
            int? prevPct = e.LastPercent;

            if (hardwareCharging == true)
            {
                e.IsCharging = true;
                e.ChargeBaseline ??= prevPct ?? percent;
                e.LastRiseUtc = utcNow;
            }
            else if (hardwareCharging == false)
            {
                e.IsCharging = false;
                e.ChargeBaseline = null;
                if (percent is int pf) e.LowWatermark = pf;
            }
            else if (percent is int p && prevPct is int prev)
            {
                if (p < prev)
                {
                    e.IsCharging = false;
                    e.ChargeBaseline = null;
                    e.LowWatermark = p;
                }
                else if (p > prev)
                {
                    int floor = e.LowWatermark ?? prev;
                    // Ignore a single +1% calibration drift (e.g., cached PnP 82% -> live GATT 83%);
                    // confirm charging once battery rises at least +2% above floor without dropping.
                    if (e.IsCharging || (p - floor) >= 2)
                    {
                        e.IsCharging = true;
                        e.ChargeBaseline ??= floor;
                        e.LastRiseUtc = utcNow;
                    }
                }
                else if (e.IsCharging && p < 100 && (utcNow - e.LastRiseUtc) > TimeSpan.FromSeconds(65))
                {
                    e.IsCharging = false;
                    e.ChargeBaseline = null;
                    e.LowWatermark = p;
                }
            }
            else if (e.IsCharging && (utcNow - e.LastRiseUtc) > TimeSpan.FromSeconds(65))
            {
                e.IsCharging = false;
                e.ChargeBaseline = null;
            }

            if (percent is int curPct)
            {
                var clamped = Math.Clamp(curPct, 0, 100);
                e.LastPercent = clamped;
                if (e.LowWatermark is null || clamped < e.LowWatermark.Value)
                    e.LowWatermark = clamped;
            }

            bool reachedChargeTarget = false;
            if (e.IsCharging && e.LastPercent is int pctNow && pctNow >= ChargeTargetAlertPercent)
            {
                if (!e.Target80Alerted)
                {
                    e.Target80Alerted = true;
                    reachedChargeTarget = true;
                }
            }
            else if (!e.IsCharging && (e.LastPercent is null || e.LastPercent.Value < ChargeTargetAlertPercent - 2))
            {
                e.Target80Alerted = false;
            }

            int delta = e.IsCharging && e.LastPercent is int cp && e.ChargeBaseline is int cb && cp >= cb
                ? cp - cb
                : 0;
            bool justStarted = !wasCharging && e.IsCharging;
            bool tickedUp = e.IsCharging && e.LastPercent is int np && prevPct is int op && np > op;
            return new MobileBatteryTelemetryResult(e.IsCharging, delta, justStarted, tickedUp, reachedChargeTarget);
        }
    }

    public void Clear(string deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return;
        lock (_gate) _entries.Remove(deviceName);
    }
}
