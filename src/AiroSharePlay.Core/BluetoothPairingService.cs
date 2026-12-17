using System.Runtime.InteropServices;
using System.IO;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Networking.Sockets;

namespace AiroSharePlay.Core;

public enum BtPairingStage
{
    Idle,
    RequestingPermission,
    Pairing,
    ConfirmPinMatch,
    DisplayPin,
    ProvidePin,
    Connecting,
    Succeeded,
    Failed,
}

public sealed record BtPairingTarget(
    string Id,
    string Name,
    string Kind,
    ulong BluetoothAddress,
    bool IsPaired,
    bool IsBle = true);

public sealed record BtPairingSessionState(
    BtPairingStage Stage,
    string DeviceId,
    string DeviceName,
    string Kind,
    bool IsPaired,
    string Title,
    string Message,
    string Pin = "",
    bool AllowRePair = false,
    bool IsPermissionRepair = false);

/// <summary>
/// Performs Windows WinRT Bluetooth permission checks, custom in-app pairing (passkey / PIN / confirm),
/// and profile service activation completely inside AiroNotch without opening Windows Settings.
/// </summary>
public sealed class BluetoothPairingService : IDisposable
{
    static readonly Guid HfpServiceClassGuid = new("0000111E-0000-1000-8000-00805F9B34FB");
    static readonly Guid HfpAgServiceClassGuid = new("0000111F-0000-1000-8000-00805F9B34FB");
    static readonly Guid PbapPseServiceClassGuid = new("0000112F-0000-1000-8000-00805F9B34FB");
    static readonly Guid AudioSourceServiceClassGuid = new("0000110A-0000-1000-8000-00805F9B34FB");
    static readonly Guid A2dpSinkServiceClassGuid = new("0000110B-0000-1000-8000-00805F9B34FB");

    readonly object _gate = new();
    BtPairingTarget? _target;
    BtPairingSessionState _state = new(BtPairingStage.Idle, "", "", "", false, "", "");
    CancellationTokenSource? _cts;
    TaskCompletionSource<(bool Accept, string Pin)>? _promptTcs;

    public event Action<BtPairingSessionState>? StateChanged;

    public BtPairingSessionState State
    {
        get { lock (_gate) return _state; }
    }

    public void BeginRequest(BtPairingTarget target, bool isPermissionRepair = false)
    {
        CancelInternal(resetToIdle: false);
        lock (_gate)
        {
            _target = target;
            _cts = new CancellationTokenSource();
            var title = isPermissionRepair
                ? $"Grant Permissions · {target.Name}"
                : target.IsPaired
                    ? $"Connect {target.Name}?"
                    : $"Pair with {target.Name}?";
            var msg = isPermissionRepair
                ? "Allow AiroNotch to access Bluetooth permissions and sync Contacts, Messages & Notifications in-app."
                : target.IsPaired
                    ? "Allow AiroNotch to request Bluetooth access and connect this device directly in-app."
                    : "Allow AiroNotch to request Windows Bluetooth permission and pair this device inside the app.";
            SetStateLocked(new BtPairingSessionState(
                BtPairingStage.RequestingPermission,
                target.Id,
                target.Name,
                target.Kind,
                target.IsPaired,
                title,
                msg,
                AllowRePair: target.IsPaired,
                IsPermissionRepair: isPermissionRepair));
        }
    }

    public void RespondToPrompt(bool accept, string pin = "", bool forceRePair = false)
    {
        TaskCompletionSource<(bool Accept, string Pin)>? tcs;
        BtPairingStage stage;
        BtPairingTarget? target;
        bool isPermRepair;
        CancellationToken ct;

        lock (_gate)
        {
            tcs = _promptTcs;
            stage = _state.Stage;
            target = _target;
            isPermRepair = _state.IsPermissionRepair;
            ct = _cts?.Token ?? CancellationToken.None;
        }

        if (tcs is not null)
        {
            tcs.TrySetResult((accept, pin));
            return;
        }

        if (!accept || target is null)
        {
            Cancel();
            return;
        }

        if (stage == BtPairingStage.RequestingPermission)
        {
            _ = RunWorkflowAsync(target, forceRePair, isPermRepair, ct);
        }
    }

    public void Cancel() => CancelInternal(resetToIdle: true);

    public void Dispose() => CancelInternal(resetToIdle: false);

    void CancelInternal(bool resetToIdle)
    {
        TaskCompletionSource<(bool, string)>? tcs;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            tcs = _promptTcs;
            _promptTcs = null;
            cts = _cts;
            _cts = null;
            if (resetToIdle)
            {
                _target = null;
                SetStateLocked(new BtPairingSessionState(BtPairingStage.Idle, "", "", "", false, "", ""));
            }
        }
        tcs?.TrySetResult((false, ""));
        try { cts?.Cancel(); cts?.Dispose(); } catch { }
    }

    void SetState(BtPairingSessionState next)
    {
        lock (_gate) SetStateLocked(next);
    }

    void SetStateLocked(BtPairingSessionState next)
    {
        _state = next;
        StateChanged?.Invoke(next);
    }

    async Task RunWorkflowAsync(BtPairingTarget target, bool forceRePair, bool isPermissionRepair, CancellationToken ct)
    {
        try
        {
            SetState(new BtPairingSessionState(
                BtPairingStage.Pairing, target.Id, target.Name, target.Kind, target.IsPaired,
                "Checking Bluetooth Permission…",
                "Requesting Bluetooth radio access from Windows…",
                IsPermissionRepair: isPermissionRepair));

            var radioAccess = await Radio.RequestAccessAsync().AsTask(ct).ConfigureAwait(false);
            if (radioAccess == RadioAccessStatus.DeniedByUser || radioAccess == RadioAccessStatus.DeniedBySystem)
            {
                SetState(new BtPairingSessionState(
                    BtPairingStage.Failed, target.Id, target.Name, target.Kind, target.IsPaired,
                    "Bluetooth Permission Denied",
                    "Windows denied Bluetooth radio access to AiroNotch."));
                return;
            }

            try
            {
                var radios = await Radio.GetRadiosAsync().AsTask(ct).ConfigureAwait(false);
                var btRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                if (btRadio is not null && btRadio.State != RadioState.On)
                    await btRadio.SetStateAsync(RadioState.On).AsTask(ct).ConfigureAwait(false);
            }
            catch { }

            var devInfo = await ResolveDeviceInfoAsync(target, ct).ConfigureAwait(false);
            if (devInfo is null)
            {
                SetState(new BtPairingSessionState(
                    BtPairingStage.Failed, target.Id, target.Name, target.Kind, target.IsPaired,
                    $"{target.Name} Not Reachable",
                    "Make sure Bluetooth is ON and discoverable on your device, then tap Scan."));
                return;
            }

            target = target with { Id = devInfo.Id, IsPaired = devInfo.Pairing.IsPaired };
            await RequestDeviceAccessAsync(devInfo.Id, ct).ConfigureAwait(false);

            if (forceRePair)
            {
                SetState(new BtPairingSessionState(
                    BtPairingStage.Pairing, target.Id, target.Name, target.Kind, false,
                    $"Re-pairing {target.Name}…",
                    "Clearing old Classic & BLE bonds to trigger fresh phone permissions…",
                    IsPermissionRepair: isPermissionRepair));
                await UnpairAllMatchingAsync(devInfo, target, ct).ConfigureAwait(false);
                await Task.Delay(750, ct).ConfigureAwait(false);
                devInfo = await ResolveDeviceInfoAsync(target with { Id = "" }, ct).ConfigureAwait(false) ?? devInfo;
            }

            if (!devInfo.Pairing.IsPaired)
            {
                SetState(new BtPairingSessionState(
                    BtPairingStage.Pairing, target.Id, target.Name, target.Kind, false,
                    $"Pairing with {target.Name}…",
                    "Initiating in-app Bluetooth pairing. Accept on your device if prompted.",
                    IsPermissionRepair: isPermissionRepair));

                var pairResult = await PairCustomAsync(devInfo, target, isPermissionRepair, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;

                if (pairResult.Status != DevicePairingResultStatus.Paired &&
                    pairResult.Status != DevicePairingResultStatus.AlreadyPaired)
                {
                    SetState(new BtPairingSessionState(
                        BtPairingStage.Failed, target.Id, target.Name, target.Kind, false,
                        $"Pairing Failed · {target.Name}",
                        FormatPairingStatus(pairResult.Status)));
                    return;
                }
            }

            SetState(new BtPairingSessionState(
                BtPairingStage.Connecting, target.Id, target.Name, target.Kind, true,
                $"Connecting {target.Name}…",
                "Activating Bluetooth services & permissions in-app…",
                IsPermissionRepair: isPermissionRepair));

            using (var profCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                profCts.CancelAfter(TimeSpan.FromSeconds(6));
                await ConnectDeviceProfilesAsync(devInfo.Id, target, profCts.Token).ConfigureAwait(false);
            }

            string? permissionNote = null;
            if (OnCompletedRefreshAsync is { } refresh)
            {
                using var refCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                refCts.CancelAfter(TimeSpan.FromSeconds(14));
                try
                {
                    permissionNote = await refresh(target, isPermissionRepair).WaitAsync(refCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    AppLogger.Write("bluetooth", "Post-connect refresh timed out; continuing cleanly");
                }
            }

            if (!string.IsNullOrWhiteSpace(permissionNote))
            {
                SetState(new BtPairingSessionState(
                    BtPairingStage.RequestingPermission, target.Id, target.Name, target.Kind, true,
                    $"Phone Permission Needed · {target.Name}",
                    permissionNote,
                    AllowRePair: true,
                    IsPermissionRepair: true));
                return;
            }

            SetState(new BtPairingSessionState(
                BtPairingStage.Succeeded, target.Id, target.Name, target.Kind, true,
                $"{target.Name} Connected",
                isPermissionRepair
                    ? "Bluetooth permissions, contacts & services synced in AiroNotch."
                    : "Paired and connected inside AiroNotch.",
                IsPermissionRepair: isPermissionRepair));
        }
        catch (OperationCanceledException)
        {
            CancelInternal(resetToIdle: true);
        }
        catch (Exception ex)
        {
            SetState(new BtPairingSessionState(
                BtPairingStage.Failed, target.Id, target.Name, target.Kind, target.IsPaired,
                $"Bluetooth Error · {target.Name}",
                ex.Message));
        }
    }

    public Func<BtPairingTarget, bool, Task<string?>>? OnCompletedRefreshAsync { get; set; }

    /// <summary>
    /// Quietly attempts to wake & reconnect a previously paired Bluetooth device's Classic &amp; BLE
    /// profiles at app startup / reboot or when the user taps Retry. Does not invoke interactive pairing UI.
    /// </summary>
    public static bool MatchesPairedName(string? candidate, string? target)
    {
        var a = BluetoothAccessProfile.NormalizeKey(candidate);
        var b = BluetoothAccessProfile.NormalizeKey(target);
        return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
               string.Equals(a, b, StringComparison.Ordinal);
    }

    public static async Task<(bool PairedFound, bool DeviceReachable, string ResolvedName)> TryAutoConnectProfilesAsync(
        BtPairingTarget target, CancellationToken ct)
    {
        var devInfo = await ResolveDeviceInfoAsync(target, ct).ConfigureAwait(false);
        if (devInfo is null || !devInfo.Pairing.IsPaired)
            return (false, false, target.Name);

        var resolvedName = string.IsNullOrWhiteSpace(devInfo.Name) ? target.Name : devInfo.Name.Trim();
        await RequestDeviceAccessAsync(devInfo.Id, ct).ConfigureAwait(false);

        using var profCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        profCts.CancelAfter(TimeSpan.FromSeconds(8));

        var classicTask = ConnectDeviceProfilesAsync(
            devInfo.Id,
            target with { Id = devInfo.Id, Name = resolvedName, IsPaired = true },
            profCts.Token);
        var bleTask = (target.IsBle || string.Equals(target.Kind, "Phone", StringComparison.OrdinalIgnoreCase))
            ? WakeMatchingBleProfilesAsync(resolvedName, target.BluetoothAddress, profCts.Token)
            : Task.FromResult(false);

        await Task.WhenAll(classicTask, bleTask).ConfigureAwait(false);
        bool reachable = (await classicTask.ConfigureAwait(false)) || (await bleTask.ConfigureAwait(false));
        return (true, reachable, resolvedName);
    }

    static async Task<bool> WakeMatchingBleProfilesAsync(string deviceName, ulong classicOrKnownAddr, CancellationToken ct)
    {
        try
        {
            using var leCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            leCts.CancelAfter(TimeSpan.FromSeconds(4.5));

            var bleList = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true))
                .AsTask(leCts.Token).ConfigureAwait(false);
            foreach (var bleInfo in bleList)
            {
                if (!MatchesPairedName(bleInfo.Name, deviceName)) continue;
                try
                {
                    using var le = await BluetoothLEDevice.FromIdAsync(bleInfo.Id).AsTask(leCts.Token).ConfigureAwait(false);
                    if (le is null) continue;
                    try { await le.RequestAccessAsync().AsTask(leCts.Token).ConfigureAwait(false); } catch { }
                    var gs = await le.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(leCts.Token).ConfigureAwait(false);
                    if (gs.Status == GattCommunicationStatus.Success && gs.Services.Count > 0)
                    {
                        using var session = await GattSession.FromDeviceIdAsync(le.BluetoothDeviceId).AsTask(leCts.Token).ConfigureAwait(false);
                        if (session is not null) session.MaintainConnection = true;
                        AppLogger.Write("bluetooth", $"PC-initiated BLE GATT wake succeeded for {deviceName} ({gs.Services.Count} services)");
                        return true;
                    }
                    if (le.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        return true;
                }
                catch { }
            }

            if (classicOrKnownAddr != 0)
            {
                using var le = await BluetoothLEDevice.FromBluetoothAddressAsync(classicOrKnownAddr).AsTask(leCts.Token).ConfigureAwait(false);
                if (le is not null)
                {
                    var gs = await le.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(leCts.Token).ConfigureAwait(false);
                    return gs.Status == GattCommunicationStatus.Success && gs.Services.Count > 0;
                }
            }
        }
        catch { }
        return false;
    }

    static async Task UnpairAllMatchingAsync(DeviceInformation primary, BtPairingTarget target, CancellationToken ct)
    {
        try { if (primary.Pairing.IsPaired) await primary.Pairing.UnpairAsync().AsTask(ct).ConfigureAwait(false); } catch { }
        foreach (var sel in new[]
        {
            BluetoothDevice.GetDeviceSelectorFromPairingState(true),
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
        })
        {
            try
            {
                var paired = await DeviceInformation.FindAllAsync(sel).AsTask(ct).ConfigureAwait(false);
                foreach (var d in paired)
                {
                    if (!d.Pairing.IsPaired) continue;
                    bool nameMatch = !string.IsNullOrWhiteSpace(target.Name) &&
                        (string.Equals(d.Name?.Trim(), target.Name, StringComparison.OrdinalIgnoreCase) ||
                         d.Name?.Contains(target.Name, StringComparison.OrdinalIgnoreCase) == true);
                    bool addrMatch = target.BluetoothAddress != 0 &&
                        d.Id.Replace(":", "", StringComparison.Ordinal).Contains(target.BluetoothAddress.ToString("X12"), StringComparison.OrdinalIgnoreCase);
                    if (nameMatch || addrMatch)
                    {
                        try { await d.Pairing.UnpairAsync().AsTask(ct).ConfigureAwait(false); } catch { }
                    }
                }
            }
            catch { }
        }
    }

    async Task<DevicePairingResult> PairCustomAsync(
        DeviceInformation devInfo,
        BtPairingTarget target,
        bool isPermissionRepair,
        CancellationToken ct)
    {
        var custom = devInfo.Pairing.Custom;
        const DevicePairingKinds kinds =
            DevicePairingKinds.ConfirmOnly |
            DevicePairingKinds.ConfirmPinMatch |
            DevicePairingKinds.DisplayPin |
            DevicePairingKinds.ProvidePin;

        void OnPairingRequested(DeviceInformationCustomPairing customSender, DevicePairingRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            _ = Task.Run(async () =>
            {
                try
                {
                    if (args.PairingKind == DevicePairingKinds.DisplayPin)
                    {
                        SetState(new BtPairingSessionState(
                            BtPairingStage.DisplayPin, target.Id, target.Name, target.Kind, false,
                            $"Enter PIN on {target.Name}",
                            $"Enter {args.Pin} on {target.Name} to finish pairing.",
                            Pin: args.Pin,
                            IsPermissionRepair: isPermissionRepair));
                        args.Accept();
                        return;
                    }

                    var tcs = new TaskCompletionSource<(bool Accept, string Pin)>(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (_gate) { _promptTcs = tcs; }

                    switch (args.PairingKind)
                    {
                        case DevicePairingKinds.ConfirmPinMatch:
                            SetState(new BtPairingSessionState(
                                BtPairingStage.ConfirmPinMatch, target.Id, target.Name, target.Kind, false,
                                $"Confirm Code · {target.Name}",
                                $"Verify this code matches the prompt on {target.Name}:",
                                Pin: args.Pin,
                                IsPermissionRepair: isPermissionRepair));
                            break;
                        case DevicePairingKinds.ProvidePin:
                            SetState(new BtPairingSessionState(
                                BtPairingStage.ProvidePin, target.Id, target.Name, target.Kind, false,
                                $"Enter PIN · {target.Name}",
                                "Type the device pairing PIN below:",
                                IsPermissionRepair: isPermissionRepair));
                            break;
                        default:
                            SetState(new BtPairingSessionState(
                                BtPairingStage.ConfirmPinMatch, target.Id, target.Name, target.Kind, false,
                                $"Confirm Pairing · {target.Name}",
                                $"Allow pairing with {target.Name}? Confirm on your device too.",
                                IsPermissionRepair: isPermissionRepair));
                            break;
                    }

                    using var reg = ct.Register(() => tcs.TrySetResult((false, "")));
                    var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(55), ct)).ConfigureAwait(false);
                    var (accepted, pin) = completed == tcs.Task ? await tcs.Task.ConfigureAwait(false) : (false, "");

                    lock (_gate) { if (ReferenceEquals(_promptTcs, tcs)) _promptTcs = null; }

                    if (accepted)
                    {
                        SetState(new BtPairingSessionState(
                            BtPairingStage.Pairing, target.Id, target.Name, target.Kind, false,
                            $"Completing Pairing · {target.Name}",
                            "Finalizing Bluetooth keys…",
                            IsPermissionRepair: isPermissionRepair));

                        if (args.PairingKind == DevicePairingKinds.ProvidePin && !string.IsNullOrWhiteSpace(pin))
                            args.Accept(pin.Trim());
                        else
                            args.Accept();
                    }
                }
                catch { }
                finally
                {
                    deferral.Complete();
                }
            }, ct);
        }

        custom.PairingRequested += OnPairingRequested;
        try
        {
            var res = await custom.PairAsync(kinds, DevicePairingProtectionLevel.EncryptionAndAuthentication).AsTask(ct).ConfigureAwait(false);
            if (res.Status == DevicePairingResultStatus.ProtectionLevelCouldNotBeMet)
                res = await custom.PairAsync(kinds, DevicePairingProtectionLevel.Default).AsTask(ct).ConfigureAwait(false);
            return res;
        }
        finally
        {
            custom.PairingRequested -= OnPairingRequested;
            lock (_gate)
            {
                _promptTcs?.TrySetResult((false, ""));
                _promptTcs = null;
            }
        }
    }

    static async Task<DeviceInformation?> ResolveDeviceInfoAsync(BtPairingTarget target, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(target.Id) &&
            (target.Id.StartsWith("Bluetooth", StringComparison.OrdinalIgnoreCase) || target.Id.Contains("#Bluetooth", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var direct = await DeviceInformation.CreateFromIdAsync(target.Id).AsTask(ct).ConfigureAwait(false);
                if (direct is not null) return direct;
            }
            catch { }
        }

        if (target.BluetoothAddress != 0)
        {
            if (target.IsBle)
            {
                try
                {
                    using var le = await BluetoothLEDevice.FromBluetoothAddressAsync(target.BluetoothAddress).AsTask(ct).ConfigureAwait(false);
                    if (le?.DeviceInformation is not null) return le.DeviceInformation;
                }
                catch { }
            }
            try
            {
                using var cl = await BluetoothDevice.FromBluetoothAddressAsync(target.BluetoothAddress).AsTask(ct).ConfigureAwait(false);
                if (cl?.DeviceInformation is not null) return cl.DeviceInformation;
            }
            catch { }
            if (!target.IsBle)
            {
                try
                {
                    using var le = await BluetoothLEDevice.FromBluetoothAddressAsync(target.BluetoothAddress).AsTask(ct).ConfigureAwait(false);
                    if (le?.DeviceInformation is not null) return le.DeviceInformation;
                }
                catch { }
            }
        }

        // Fallback search across paired + unpaired Classic & BLE device selectors by name
        var selectors = new[]
        {
            BluetoothDevice.GetDeviceSelectorFromPairingState(false),
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(false),
            BluetoothDevice.GetDeviceSelectorFromPairingState(true),
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
        };
        foreach (var sel in selectors)
        {
            try
            {
                var found = await DeviceInformation.FindAllAsync(sel).AsTask(ct).ConfigureAwait(false);
                var match = found.FirstOrDefault(d =>
                    string.Equals(d.Name?.Trim(), target.Name, StringComparison.OrdinalIgnoreCase) ||
                    d.Name?.Contains(target.Name, StringComparison.OrdinalIgnoreCase) == true);
                if (match is not null) return match;
            }
            catch { }
        }
        return null;
    }

    static async Task RequestDeviceAccessAsync(string deviceId, CancellationToken ct)
    {
        try
        {
            if (deviceId.Contains("BluetoothLE", StringComparison.OrdinalIgnoreCase))
            {
                using var le = await BluetoothLEDevice.FromIdAsync(deviceId).AsTask(ct).ConfigureAwait(false);
                if (le is not null) await le.RequestAccessAsync().AsTask(ct).ConfigureAwait(false);
            }
            else
            {
                using var cl = await BluetoothDevice.FromIdAsync(deviceId).AsTask(ct).ConfigureAwait(false);
                if (cl is not null) await cl.RequestAccessAsync().AsTask(ct).ConfigureAwait(false);
            }
        }
        catch { }
    }

    static async Task<bool> ConnectDeviceProfilesAsync(string deviceId, BtPairingTarget target, CancellationToken ct)
    {
        ulong addr = target.BluetoothAddress;
        bool reachable = false;
        static async Task WithStepTimeout(Func<CancellationToken, Task> op, int ms, CancellationToken parentCt)
        {
            using var step = CancellationTokenSource.CreateLinkedTokenSource(parentCt);
            step.CancelAfter(ms);
            try { await op(step.Token).ConfigureAwait(false); } catch { }
        }

        await WithStepTimeout(async t =>
        {
            if (deviceId.Contains("BluetoothLE", StringComparison.OrdinalIgnoreCase))
            {
                using var le = await BluetoothLEDevice.FromIdAsync(deviceId).AsTask(t).ConfigureAwait(false);
                if (le is not null)
                {
                    if (addr == 0) addr = le.BluetoothAddress;
                    if (le.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        reachable = true;
                    await le.RequestAccessAsync().AsTask(t).ConfigureAwait(false);
                }
            }
            else
            {
                using var cl = await BluetoothDevice.FromIdAsync(deviceId).AsTask(t).ConfigureAwait(false);
                if (cl is not null)
                {
                    if (addr == 0) addr = cl.BluetoothAddress;
                    if (cl.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        reachable = true;
                    await cl.RequestAccessAsync().AsTask(t).ConfigureAwait(false);
                }
            }
        }, 2000, ct).ConfigureAwait(false);

        if (addr == 0 && !string.IsNullOrWhiteSpace(target.Name) && !ct.IsCancellationRequested)
        {
            await WithStepTimeout(async t =>
            {
                var classicPaired = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true))
                    .AsTask(t).ConfigureAwait(false);
                var match = classicPaired.FirstOrDefault(d => MatchesPairedName(d.Name, target.Name));
                if (match is not null)
                {
                    using var cl = await BluetoothDevice.FromIdAsync(match.Id).AsTask(t).ConfigureAwait(false);
                    if (cl is not null)
                    {
                        addr = cl.BluetoothAddress;
                        if (cl.ConnectionStatus == BluetoothConnectionStatus.Connected)
                            reachable = true;
                    }
                }
            }, 2000, ct).ConfigureAwait(false);
        }

        if (addr != 0 && !ct.IsCancellationRequested)
        {
            if (string.Equals(target.Kind, "Phone", StringComparison.OrdinalIgnoreCase))
            {
                EnableClassicService(addr, HfpAgServiceClassGuid);
                EnableClassicService(addr, AudioSourceServiceClassGuid);
                EnableClassicService(addr, PbapPseServiceClassGuid);
            }
            else
            {
                EnableClassicService(addr, HfpServiceClassGuid);
                EnableClassicService(addr, A2dpSinkServiceClassGuid);
            }

            // Force active Classic BR/EDR ACL paging using Cached RFCOMM endpoints FIRST (<50ms)
            // so we page immediately without blocking 4.5s on uncached SDP first.
            await WithStepTimeout(async t =>
            {
                using var cl = await BluetoothDevice.FromBluetoothAddressAsync(addr).AsTask(t).ConfigureAwait(false);
                if (cl is null) return;
                if (cl.ConnectionStatus == BluetoothConnectionStatus.Connected)
                {
                    reachable = true;
                    return;
                }
                await cl.RequestAccessAsync().AsTask(t).ConfigureAwait(false);

                var r = await cl.GetRfcommServicesAsync(BluetoothCacheMode.Cached).AsTask(t).ConfigureAwait(false);
                if (r.Services.Count == 0)
                    r = await cl.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask(t).ConfigureAwait(false);

                var wakeSvc =
                    r.Services.FirstOrDefault(s => s.ServiceId.Uuid == HfpAgServiceClassGuid) ??
                    r.Services.FirstOrDefault(s => s.ServiceId.Uuid == PbapPseServiceClassGuid) ??
                    r.Services.FirstOrDefault(s => s.ServiceId.Uuid == HfpServiceClassGuid) ??
                    r.Services.FirstOrDefault();

                if (wakeSvc is not null)
                {
                    try { await wakeSvc.RequestAccessAsync().AsTask(t).ConfigureAwait(false); } catch { }
                    if (cl.ConnectionStatus == BluetoothConnectionStatus.Connected)
                    {
                        reachable = true;
                        return;
                    }

                    using var sock = new StreamSocket();
                    try
                    {
                        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(t);
                        connCts.CancelAfter(TimeSpan.FromSeconds(3.5));
                        await sock.ConnectAsync(
                            wakeSvc.ConnectionHostName,
                            wakeSvc.ConnectionServiceName,
                            SocketProtectionLevel.BluetoothEncryptionWithAuthentication).AsTask(connCts.Token).ConfigureAwait(false);
                        reachable = true;
                        AppLogger.Write("bluetooth", $"PC-initiated RFCOMM wake succeeded for {target.Name} ({wakeSvc.ServiceId.Uuid})");
                        if (wakeSvc.ServiceId.Uuid == HfpAgServiceClassGuid)
                        {
                            var at = Encoding.ASCII.GetBytes("AT+BRSF=23\r");
                            var outS = sock.OutputStream.AsStreamForWrite();
                            await outS.WriteAsync(at, connCts.Token).ConfigureAwait(false);
                            await outS.FlushAsync(connCts.Token).ConfigureAwait(false);
                            await Task.Delay(180, connCts.Token).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Write("bluetooth", $"PC-initiated RFCOMM wake note ({target.Name}): {ex.Message}");
                    }
                }
            }, 5200, ct).ConfigureAwait(false);

            // Second fallback for Phones/Audio: trigger Windows AudioPlaybackConnection (A2DP Sink) with strict 3s cap
            if (!reachable && !ct.IsCancellationRequested)
            {
                await WithStepTimeout(async t =>
                {
                    var sel = Windows.Media.Audio.AudioPlaybackConnection.GetDeviceSelector();
                    var list = await DeviceInformation.FindAllAsync(sel).AsTask(t).ConfigureAwait(false);
                    var macHex = addr.ToString("X12");
                    var endpoint = list?.FirstOrDefault(d =>
                        (d.Id ?? "").Replace(":", "", StringComparison.Ordinal).Contains(macHex, StringComparison.OrdinalIgnoreCase) ||
                        MatchesPairedName(d.Name, target.Name));
                    if (endpoint is null) return;
                    using var a2dp = Windows.Media.Audio.AudioPlaybackConnection.TryCreateFromId(endpoint.Id);
                    if (a2dp is null) return;
                    await a2dp.StartAsync().AsTask(t).ConfigureAwait(false);
                    var openTask = a2dp.OpenAsync().AsTask(t);
                    var done = await Task.WhenAny(openTask, Task.Delay(2800, t)).ConfigureAwait(false);
                    if (done == openTask)
                    {
                        var openRes = await openTask.ConfigureAwait(false);
                        if (openRes.Status == Windows.Media.Audio.AudioPlaybackConnectionOpenResultStatus.Success)
                        {
                            reachable = true;
                            AppLogger.Write("bluetooth", $"PC-initiated A2DP AudioPlaybackConnection wake succeeded for {target.Name}");
                        }
                    }
                }, 3600, ct).ConfigureAwait(false);
            }
        }
        return reachable;
    }

    static void EnableClassicService(ulong btAddress, Guid serviceGuid)
    {
        try
        {
            var info = new BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>(),
                Address = btAddress,
            };
            var g = serviceGuid;
            _ = BluetoothSetServiceState(IntPtr.Zero, ref info, ref g, 0x01 /* BLUETOOTH_SERVICE_ENABLE */);
        }
        catch { }
    }

    public static string FormatPairingStatus(DevicePairingResultStatus status) => status switch
    {
        DevicePairingResultStatus.Paired => "Paired",
        DevicePairingResultStatus.AlreadyPaired => "Already paired",
        DevicePairingResultStatus.NotReadyToPair => "Device is not ready to pair. Make sure Bluetooth is discoverable.",
        DevicePairingResultStatus.NotPaired => "Pairing did not complete.",
        DevicePairingResultStatus.ConnectionRejected => "Pairing was rejected by the device.",
        DevicePairingResultStatus.TooManyConnections => "Too many active Bluetooth connections.",
        DevicePairingResultStatus.HardwareFailure => "Bluetooth adapter reported a hardware error.",
        DevicePairingResultStatus.AuthenticationTimeout => "Pairing timed out waiting for confirmation.",
        DevicePairingResultStatus.AuthenticationNotAllowed => "Authentication not allowed by the remote device.",
        DevicePairingResultStatus.AuthenticationFailure => "Passkey / authentication failed.",
        DevicePairingResultStatus.NoSupportedProfiles => "No compatible Bluetooth profiles found.",
        DevicePairingResultStatus.ProtectionLevelCouldNotBeMet => "Device refused encrypted pairing.",
        DevicePairingResultStatus.AccessDenied => "Windows denied pairing permission.",
        DevicePairingResultStatus.RejectedByHandler => "Pairing was cancelled in AiroNotch.",
        _ => $"Pairing status: {status}",
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        public int fConnected;
        public int fRemembered;
        public int fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;
    }

    [DllImport("bthprops.cpl", SetLastError = true)]
    static extern uint BluetoothSetServiceState(
        IntPtr hRadio,
        ref BLUETOOTH_DEVICE_INFO pbtdi,
        ref Guid pGuidService,
        uint dwServiceFlags);

    public static int NativeDeviceInfoStructSize => Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>();
}
