using System.Buffers.Binary;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using AiroSharePlay.Core.Plugins;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace AiroSharePlay.Core;

public readonly record struct AncsNotificationHeader(
    byte EventId,
    byte Flags,
    byte CategoryId,
    byte CategoryCount,
    uint Uid)
{
    public bool IsSilent => (Flags & AncsProtocol.FlagSilent) != 0;
    public bool IsPreExisting => (Flags & AncsProtocol.FlagPreExisting) != 0;
    public bool HasPositiveAction => (Flags & AncsProtocol.FlagPositiveAction) != 0;
    public bool HasNegativeAction => (Flags & AncsProtocol.FlagNegativeAction) != 0;
}

public sealed record AncsPhoneNotification(
    uint Uid,
    byte CategoryId,
    string AppId,
    string AppName,
    string Title,
    string Subtitle,
    string Message,
    bool IsMessage,
    DateTimeOffset ReceivedAtUtc,
    bool IsPreExisting = false,
    bool IsSilent = false);

public sealed record AncsNotificationDetails(
    uint Uid,
    string AppId,
    string Title,
    string Subtitle,
    string Message,
    string Date,
    string PositiveLabel,
    string NegativeLabel);

public static class AncsProtocol
{
    public static readonly Guid AncsServiceUuid = new("7905f431-b5ce-4e99-a40f-4b1e122d00d0");
    public static readonly Guid NotificationSourceUuid = new("9fbf120d-6301-42d9-8c58-25e699a21dbd");
    public static readonly Guid ControlPointUuid = new("69d1d8f3-45e1-49a8-9821-9bbdfdaad9d9");
    public static readonly Guid DataSourceUuid = new("22eac6e9-24d6-4bb5-be44-b36ace7c7bfb");

    public static readonly Guid BatteryServiceUuid = new("0000180f-0000-1000-8000-00805f9b34fb");
    public static readonly Guid BatteryLevelUuid = new("00002a19-0000-1000-8000-00805f9b34fb");
    public static readonly Guid BatteryPowerStateUuid = new("00002a1a-0000-1000-8000-00805f9b34fb");
    public static readonly Guid BatteryLevelStatusUuid = new("00002a1b-0000-1000-8000-00805f9b34fb");
    public static readonly Guid DeviceInfoServiceUuid = new("0000180a-0000-1000-8000-00805f9b34fb");
    public static readonly Guid ModelNumberUuid = new("00002a24-0000-1000-8000-00805f9b34fb");
    public static readonly Guid ManufacturerUuid = new("00002a29-0000-1000-8000-00805f9b34fb");

    public const byte EventAdded = 0;
    public const byte EventModified = 1;
    public const byte EventRemoved = 2;

    public const byte FlagSilent = 1 << 0;
    public const byte FlagImportant = 1 << 1;
    public const byte FlagPreExisting = 1 << 2;
    public const byte FlagPositiveAction = 1 << 3;
    public const byte FlagNegativeAction = 1 << 4;

    public const byte CatIncomingCall = 1;
    public const byte CatMissedCall = 2;
    public const byte CatVoicemail = 3;
    public const byte CatActiveCall = 12;

    public const byte CmdGetNotificationAttributes = 0;
    public const byte CmdPerformNotificationAction = 2;

    public const byte ActionPositive = 0;
    public const byte ActionNegative = 1;

    public const byte AttrAppId = 0;
    public const byte AttrTitle = 1;
    public const byte AttrSubtitle = 2;
    public const byte AttrMessage = 3;
    public const byte AttrMessageSize = 4;
    public const byte AttrDate = 5;
    public const byte AttrPositiveLabel = 6;
    public const byte AttrNegativeLabel = 7;

    public static AncsNotificationHeader? ParseNotificationSource(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) return null;
        return new AncsNotificationHeader(
            EventId: data[0],
            Flags: data[1],
            CategoryId: data[2],
            CategoryCount: data[3],
            Uid: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)));
    }

    public static (byte[] Payload, byte[] ExpectedAttrIds) BuildGetAttributes(
        uint uid,
        byte flags,
        ushort titleLen = 64,
        ushort subtitleLen = 64,
        ushort messageLen = 256)
    {
        var ids = new List<byte>(7) { AttrAppId, AttrTitle, AttrSubtitle, AttrMessage, AttrDate };
        using var ms = new MemoryStream(32);
        ms.WriteByte(CmdGetNotificationAttributes);
        Span<byte> u4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u4, uid);
        ms.Write(u4);

        // AppId, Date, PositiveLabel, NegativeLabel take NO length parameter.
        ms.WriteByte(AttrAppId);
        WriteAttrWithLen(ms, AttrTitle, titleLen);
        WriteAttrWithLen(ms, AttrSubtitle, subtitleLen);
        WriteAttrWithLen(ms, AttrMessage, messageLen);
        ms.WriteByte(AttrDate);

        if ((flags & FlagPositiveAction) != 0)
        {
            ms.WriteByte(AttrPositiveLabel);
            ids.Add(AttrPositiveLabel);
        }
        if ((flags & FlagNegativeAction) != 0)
        {
            ms.WriteByte(AttrNegativeLabel);
            ids.Add(AttrNegativeLabel);
        }
        return (ms.ToArray(), ids.ToArray());

        static void WriteAttrWithLen(MemoryStream s, byte attrId, ushort maxLen)
        {
            s.WriteByte(attrId);
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(b, maxLen);
            s.Write(b);
        }
    }

    public static byte[] BuildPerformAction(uint uid, byte actionId)
    {
        var buf = new byte[6];
        buf[0] = CmdPerformNotificationAction;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(1, 4), uid);
        buf[5] = actionId;
        return buf;
    }
}

public sealed class AncsDataSourceAssembler
{
    static readonly byte[] DefaultAttrs =
    [
        AncsProtocol.AttrAppId,
        AncsProtocol.AttrTitle,
        AncsProtocol.AttrSubtitle,
        AncsProtocol.AttrMessage,
    ];

    readonly List<byte> _buf = new(512);
    readonly Dictionary<uint, byte[]> _expected = new();

    public void Expect(uint uid, byte[] attrIds)
    {
        lock (_buf)
        {
            while (_expected.Count > 128)
                _expected.Remove(_expected.Keys.First());
            _expected[uid] = attrIds;
        }
    }

    public AncsNotificationDetails? Feed(ReadOnlySpan<byte> chunk)
    {
        lock (_buf)
        {
            for (int k = 0; k < chunk.Length; k++)
                _buf.Add(chunk[k]);

            if (_buf.Count < 5) return null;

            // Resynchronize if a previous partial packet left non-command bytes at index 0
            if (_buf[0] != AncsProtocol.CmdGetNotificationAttributes)
            {
                _buf.Clear();
                return null;
            }

            Span<byte> hdr = stackalloc byte[5];
            for (int k = 0; k < 5; k++) hdr[k] = _buf[k];
            uint uid = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(1, 4));
            var wanted = _expected.TryGetValue(uid, out var w) ? w : DefaultAttrs;

            var attrs = new Dictionary<byte, string>(wanted.Length);
            int i = 5;
            while (attrs.Count < wanted.Length)
            {
                if (i + 3 > _buf.Count) return null;
                byte attrId = _buf[i];
                if (attrId > AncsProtocol.AttrNegativeLabel)
                {
                    _buf.Clear();
                    return null;
                }
                ushort len = (ushort)(_buf[i + 1] | (_buf[i + 2] << 8));
                if (i + 3 + len > _buf.Count) return null;

                var bytes = new byte[len];
                for (int j = 0; j < len; j++) bytes[j] = _buf[i + 3 + j];
                attrs[attrId] = Encoding.UTF8.GetString(bytes);
                i += 3 + len;
            }

            _buf.RemoveRange(0, Math.Min(i, _buf.Count));
            _expected.Remove(uid);

            return new AncsNotificationDetails(
                Uid: uid,
                AppId: attrs.GetValueOrDefault(AncsProtocol.AttrAppId, ""),
                Title: attrs.GetValueOrDefault(AncsProtocol.AttrTitle, ""),
                Subtitle: attrs.GetValueOrDefault(AncsProtocol.AttrSubtitle, ""),
                Message: attrs.GetValueOrDefault(AncsProtocol.AttrMessage, ""),
                Date: attrs.GetValueOrDefault(AncsProtocol.AttrDate, ""),
                PositiveLabel: attrs.GetValueOrDefault(AncsProtocol.AttrPositiveLabel, ""),
                NegativeLabel: attrs.GetValueOrDefault(AncsProtocol.AttrNegativeLabel, ""));
        }
    }
}

public sealed class AncsCallTracker
{
    readonly object _gate = new();
    CallSlot? _ringing;
    CallSlot? _active;

    sealed class CallSlot
    {
        public uint Uid;
        public uint? RingUid;
        public string Caller = "Incoming Call";
        public string DeviceName = "iPhone";
        public DateTimeOffset RingingAt;
        public DateTimeOffset? StartedAt;
        public PluginCallState State;
        public bool IsSilent;
    }

    public PluginCallRecord? OnNotification(AncsNotificationHeader header, string deviceName)
    {
        if (header.CategoryId is not (AncsProtocol.CatIncomingCall or AncsProtocol.CatMissedCall or AncsProtocol.CatActiveCall))
            return null;

        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (_ringing is not null && (now - _ringing.RingingAt).TotalSeconds > 180)
                _ringing = null;

            if (header.CategoryId == AncsProtocol.CatIncomingCall)
            {
                if (header.EventId == AncsProtocol.EventAdded)
                {
                    _ringing = new CallSlot
                    {
                        Uid = header.Uid,
                        DeviceName = deviceName,
                        RingingAt = now,
                        State = PluginCallState.Incoming,
                        IsSilent = header.IsSilent,
                    };
                    return ToRecord(_ringing);
                }
                if (header.EventId == AncsProtocol.EventModified && _ringing?.Uid == header.Uid)
                {
                    _ringing.IsSilent = header.IsSilent;
                    return ToRecord(_ringing);
                }
                if (header.EventId == AncsProtocol.EventRemoved && _ringing?.Uid == header.Uid)
                {
                    _ringing = null;
                    return _active is null
                        ? new PluginCallRecord("apple-ancs", header.Uid.ToString(), "", "", deviceName, PluginCallState.Idle, false, now)
                        : null;
                }
            }
            else if (header.CategoryId == AncsProtocol.CatActiveCall)
            {
                if (header.EventId == AncsProtocol.EventAdded)
                {
                    if (_ringing is not null)
                    {
                        var priorUid = _ringing.Uid;
                        _active = _ringing;
                        _active.RingUid = priorUid;
                        _active.Uid = header.Uid;
                        _ringing = null;
                    }
                    else
                    {
                        _active = new CallSlot
                        {
                            Uid = header.Uid,
                            DeviceName = deviceName,
                            Caller = "Active Call",
                        };
                    }
                    _active.State = PluginCallState.Active;
                    _active.StartedAt = now;
                    return ToRecord(_active);
                }
                if (header.EventId == AncsProtocol.EventRemoved && _active?.Uid == header.Uid)
                {
                    _active = null;
                    return new PluginCallRecord("apple-ancs", header.Uid.ToString(), "", "", deviceName, PluginCallState.Idle, false, now);
                }
            }
            else if (header.CategoryId == AncsProtocol.CatMissedCall && header.EventId == AncsProtocol.EventAdded)
            {
                if (_ringing is not null)
                {
                    _ringing = null;
                    return new PluginCallRecord("apple-ancs", header.Uid.ToString(), "", "", deviceName, PluginCallState.Idle, false, now);
                }
            }
        }
        return null;
    }

    public PluginCallRecord? OnDetails(AncsNotificationDetails details)
    {
        lock (_gate)
        {
            var slot = _active?.Uid == details.Uid || _active?.RingUid == details.Uid ? _active
                     : _ringing?.Uid == details.Uid ? _ringing
                     : null;
            if (slot is null) return null;
            if (!string.IsNullOrWhiteSpace(details.Title))
                slot.Caller = details.Title.Trim();
            else if (!string.IsNullOrWhiteSpace(details.Subtitle))
                slot.Caller = details.Subtitle.Trim();
            return ToRecord(slot);
        }
    }

    public uint? GetCurrentUid()
    {
        lock (_gate) return (_active ?? _ringing)?.Uid;
    }

    static PluginCallRecord ToRecord(CallSlot s) => new(
        PluginId: "apple-ancs",
        CallId: s.Uid.ToString(),
        CallerName: s.Caller,
        PhoneNumber: "",
        DeviceName: s.DeviceName,
        State: s.State,
        Muted: false,
        StartedAtUtc: s.StartedAt ?? s.RingingAt,
        IsSilent: s.IsSilent);
}

/// <summary>
/// Connects to a Windows-bonded iPhone over BLE GATT (ANCS + Battery Service 0x2A19)
/// without calling PairAsync, enabling live iPhone caller ID, Answer/Decline/End Call, and battery %.
/// </summary>
public sealed class AppleAncsService : IDisposable
{
    readonly object _gate = new();
    readonly AncsCallTracker _callTracker = new();
    readonly AncsDataSourceAssembler _assembler = new();
    readonly SemaphoreSlim _cpLock = new(1, 1);

    CancellationTokenSource? _cts;
    BluetoothLEDevice? _device;
    GattSession? _gattSession;
    GattCharacteristic? _controlPoint;
    GattCharacteristic? _notificationSource;
    GattCharacteristic? _dataSource;
    GattDeviceService? _batteryService;
    GattCharacteristic? _batteryLevel;
    GattCharacteristic? _batteryPowerState;
    GattCharacteristic? _batteryLevelStatus;

    public bool IsConnected { get; private set; }
    public string ConnectedDeviceName { get; private set; } = "";
    public ulong ConnectedBluetoothAddress { get; private set; }
    public string ModelNumber { get; private set; } = "";
    public string ManufacturerName { get; private set; } = "";
    public int? BatteryPercent { get; private set; }
    public bool? HardwareIsCharging { get; private set; }

    public event Action<PluginCallRecord>? CallStateChanged;
    public event Action<AncsPhoneNotification>? NotificationReceived;
    public event Action<uint>? NotificationRemoved;
    public event Action? DeviceInfoChanged;
    public event Action<string>? Log;
    public Func<string, ulong, string, bool>? DeviceAccessPredicate { get; set; }
    public Func<BluetoothLEDevice, CancellationToken, Task>? BleConnectedHookAsync { get; set; }
    public Func<Task>? BlePollTickHookAsync { get; set; }
    public Action? BleDisconnectedHook { get; set; }

    bool _paused;
    readonly Dictionary<uint, AncsNotificationHeader> _liveHeaders = new();
    readonly Dictionary<ulong, DateTime> _unavailableUntilUtc = new();

    public static bool ShouldProbePairedBleDevice(bool bleConnected, bool classicConnected) =>
        bleConnected || classicConnected;

    public void ClearProbeCooldown(ulong btAddress = 0)
    {
        lock (_gate)
        {
            if (btAddress == 0) _unavailableUntilUtc.Clear();
            else _unavailableUntilUtc.Remove(btAddress);
        }
    }

    static string CleanNameForMatch(string? name) =>
        BluetoothAccessProfile.NormalizeKey(
            System.Text.RegularExpressions.Regex.Replace(
                name ?? "",
                @"\s*Hands-Free\s*(AG)?\s*(Audio)?",
                "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    int _runGeneration;

    public void Start()
    {
        lock (_gate)
        {
            if (_paused || _cts is not null) return;
            _cts = new CancellationTokenSource();
            int gen = ++_runGeneration;
            var token = _cts.Token;
            _ = Task.Run(() => RunLoopAsync(token, gen));
        }
    }

    public void Pause()
    {
        CancellationTokenSource? old;
        lock (_gate)
        {
            _paused = true;
            old = _cts;
            _cts = null;
            _runGeneration++;
        }
        try { old?.Cancel(); } catch { }
    }

    public void Resume()
    {
        lock (_gate)
        {
            _paused = false;
            if (_cts is not null) return;
            _cts = new CancellationTokenSource();
            int gen = ++_runGeneration;
            var token = _cts.Token;
            _ = Task.Run(() => RunLoopAsync(token, gen));
        }
    }

    public void Restart()
    {
        CancellationTokenSource? old;
        CancellationTokenSource next;
        int gen;
        CancellationToken token;
        lock (_gate)
        {
            _paused = false;
            old = _cts;
            next = new CancellationTokenSource();
            _cts = next;
            gen = ++_runGeneration;
            token = next.Token;
        }
        try { old?.Cancel(); } catch { }
        _ = Task.Run(() => RunLoopAsync(token, gen));
    }

    public async Task<bool> PerformCallActionAsync(uint uid, bool positive)
    {
        var cp = _controlPoint;
        if (cp is null) return false;
        var payload = AncsProtocol.BuildPerformAction(uid, positive ? AncsProtocol.ActionPositive : AncsProtocol.ActionNegative);
        await _cpLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var status = await cp.WriteValueAsync(payload.AsBuffer(), GattWriteOption.WriteWithResponse);
            Log?.Invoke($"ANCS action {(positive ? "Answer" : "Decline/End")} uid={uid} -> {status}");
            return status == GattCommunicationStatus.Success;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"ANCS action failed: {ex.Message}");
            return false;
        }
        finally
        {
            _cpLock.Release();
        }
    }

    public async Task<bool> PerformCurrentCallActionAsync(bool positive)
    {
        var uid = _callTracker.GetCurrentUid();
        if (uid is null) return false;
        return await PerformCallActionAsync(uid.Value, positive).ConfigureAwait(false);
    }

    async Task RunLoopAsync(CancellationToken ct, int gen)
    {
        int backoffMs = 2500;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool connected = await TryConnectOnceAsync(ct, gen).ConfigureAwait(false);
                backoffMs = connected ? 3000 : Math.Min(30000, backoffMs + 5000);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log?.Invoke($"ANCS loop error: {ex.Message}");
                backoffMs = Math.Min(30000, backoffMs + 5000);
            }
            try { await Task.Delay(backoffMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    async Task<bool> TryConnectOnceAsync(CancellationToken ct, int gen)
    {
        var selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
        var paired = await DeviceInformation.FindAllAsync(selector);
        if (paired is null || paired.Count == 0) return false;

        // Collect currently connected Classic Bluetooth devices once so we never poke disconnected BLE phones
        // with MaintainConnection=true or Uncached GATT probes when mobile Bluetooth is turned off.
        var classicAddrs = new HashSet<ulong>();
        var classicNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var clSelector = BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            var clConnected = await DeviceInformation.FindAllAsync(clSelector);
            if (clConnected is not null)
            {
                foreach (var c in clConnected)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var clDev = await BluetoothDevice.FromIdAsync(c.Id).AsTask(ct).ConfigureAwait(false);
                        if (clDev is not null && clDev.ConnectionStatus == BluetoothConnectionStatus.Connected)
                        {
                            if (clDev.BluetoothAddress != 0) classicAddrs.Add(clDev.BluetoothAddress);
                            var cn = CleanNameForMatch(clDev.Name ?? c.Name);
                            if (!string.IsNullOrWhiteSpace(cn)) classicNames.Add(cn);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        foreach (var info in paired)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(info.Name)) continue;

            BluetoothLEDevice? dev = null;
            GattSession? session = null;
            GattDeviceService? ancsSvc = null;
            try
            {
                dev = await BluetoothLEDevice.FromIdAsync(info.Id);
                if (dev is null) continue;

                var candidateName = string.IsNullOrWhiteSpace(dev.Name) ? info.Name : dev.Name;
                if (DeviceAccessPredicate is { } gate && !gate(candidateName, dev.BluetoothAddress, info.Id))
                {
                    Log?.Invoke($"ANCS blocked unapproved Windows device: {candidateName}");
                    dev.Dispose();
                    continue;
                }

                bool bleConnected = dev.ConnectionStatus == BluetoothConnectionStatus.Connected;
                bool classicConnected =
                    (dev.BluetoothAddress != 0 && classicAddrs.Contains(dev.BluetoothAddress)) ||
                    classicNames.Contains(CleanNameForMatch(candidateName));
                if (!ShouldProbePairedBleDevice(bleConnected, classicConnected))
                {
                    dev.Dispose();
                    continue;
                }

                bool inCooldown;
                lock (_gate)
                {
                    inCooldown = dev.BluetoothAddress != 0 &&
                                 _unavailableUntilUtc.TryGetValue(dev.BluetoothAddress, out var until) &&
                                 DateTime.UtcNow < until;
                }
                if (inCooldown && !classicConnected)
                {
                    dev.Dispose();
                    continue;
                }

                try { await dev.RequestAccessAsync().AsTask(ct).ConfigureAwait(false); } catch { }

                var ancsResult = await dev.GetGattServicesForUuidAsync(AncsProtocol.AncsServiceUuid, BluetoothCacheMode.Uncached);
                if ((ancsResult.Status != GattCommunicationStatus.Success || ancsResult.Services.Count == 0) && classicConnected)
                {
                    _ = await dev.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                    ancsResult = await dev.GetGattServicesForUuidAsync(AncsProtocol.AncsServiceUuid, BluetoothCacheMode.Cached);
                }

                if (ancsResult.Status != GattCommunicationStatus.Success || ancsResult.Services.Count == 0)
                {
                    Log?.Invoke($"ANCS unavailable on {info.Name}: status={ancsResult.Status}, services={ancsResult.Services.Count}");
                    if (!classicConnected && dev.BluetoothAddress != 0)
                        lock (_gate) _unavailableUntilUtc[dev.BluetoothAddress] = DateTime.UtcNow.AddSeconds(45);
                    dev.Dispose();
                    continue;
                }

                try
                {
                    session = await GattSession.FromDeviceIdAsync(dev.BluetoothDeviceId).AsTask(ct).ConfigureAwait(false);
                    if (session is not null)
                        session.MaintainConnection = true;
                }
                catch { }

                ancsSvc = ancsResult.Services[0];
                var nsChars = await ancsSvc.GetCharacteristicsForUuidAsync(AncsProtocol.NotificationSourceUuid, BluetoothCacheMode.Uncached);
                var dsChars = await ancsSvc.GetCharacteristicsForUuidAsync(AncsProtocol.DataSourceUuid, BluetoothCacheMode.Uncached);
                var cpChars = await ancsSvc.GetCharacteristicsForUuidAsync(AncsProtocol.ControlPointUuid, BluetoothCacheMode.Uncached);

                if (nsChars.Status != GattCommunicationStatus.Success || nsChars.Characteristics.Count == 0 ||
                    dsChars.Status != GattCommunicationStatus.Success || dsChars.Characteristics.Count == 0 ||
                    cpChars.Status != GattCommunicationStatus.Success || cpChars.Characteristics.Count == 0)
                {
                    await Task.Delay(450, ct).ConfigureAwait(false);
                    nsChars = await ancsSvc.GetCharacteristicsForUuidAsync(AncsProtocol.NotificationSourceUuid, BluetoothCacheMode.Cached);
                    dsChars = await ancsSvc.GetCharacteristicsForUuidAsync(AncsProtocol.DataSourceUuid, BluetoothCacheMode.Cached);
                    cpChars = await ancsSvc.GetCharacteristicsForUuidAsync(AncsProtocol.ControlPointUuid, BluetoothCacheMode.Cached);
                }

                if (nsChars.Status != GattCommunicationStatus.Success || nsChars.Characteristics.Count == 0 ||
                    dsChars.Status != GattCommunicationStatus.Success || dsChars.Characteristics.Count == 0 ||
                    cpChars.Status != GattCommunicationStatus.Success || cpChars.Characteristics.Count == 0)
                {
                    Log?.Invoke($"ANCS chars missing on {info.Name}: ns={nsChars.Status}({nsChars.Characteristics.Count}), ds={dsChars.Status}({dsChars.Characteristics.Count}), cp={cpChars.Status}({cpChars.Characteristics.Count})");
                    ancsSvc.Dispose();
                    session?.Dispose();
                    dev.Dispose();
                    continue;
                }

                var ns = nsChars.Characteristics[0];
                var ds = dsChars.Characteristics[0];
                var cp = cpChars.Characteristics[0];

                var disconnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnStatusChanged(BluetoothLEDevice sender, object _)
                {
                    if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                        disconnected.TrySetResult(true);
                }

                dev.ConnectionStatusChanged += OnStatusChanged;
                ds.ValueChanged += OnDataSourceValueChanged;
                ns.ValueChanged += OnNotificationSourceValueChanged;

                // Race straight to Notify subscriptions without calling PairAsync().
                var dsStatus = await ds.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
                var nsStatus = await ns.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);

                if (nsStatus != GattCommunicationStatus.Success)
                {
                    Log?.Invoke($"ANCS Notify subscribe failed on {info.Name}: DS={dsStatus}, NS={nsStatus}");
                    ns.ValueChanged -= OnNotificationSourceValueChanged;
                    ds.ValueChanged -= OnDataSourceValueChanged;
                    dev.ConnectionStatusChanged -= OnStatusChanged;
                    ancsSvc.Dispose();
                    session?.Dispose();
                    dev.Dispose();
                    continue;
                }

                if (gen != _runGeneration || ct.IsCancellationRequested)
                {
                    ns.ValueChanged -= OnNotificationSourceValueChanged;
                    ds.ValueChanged -= OnDataSourceValueChanged;
                    dev.ConnectionStatusChanged -= OnStatusChanged;
                    ancsSvc.Dispose();
                    session?.Dispose();
                    dev.Dispose();
                    return false;
                }

                _device = dev;
                _gattSession = session;
                _controlPoint = cp;
                _notificationSource = ns;
                _dataSource = ds;
                ConnectedDeviceName = dev.Name ?? info.Name;
                ConnectedBluetoothAddress = dev.BluetoothAddress;
                IsConnected = true;
                Log?.Invoke($"ANCS connected to {ConnectedDeviceName} (DS={dsStatus}, NS={nsStatus})");

                await TrySubscribeBatteryAsync(dev).ConfigureAwait(false);
                if (BleConnectedHookAsync is { } hook)
                    try { await hook(dev, ct).ConfigureAwait(false); } catch { }
                DeviceInfoChanged?.Invoke();

                using var reg = ct.Register(() => disconnected.TrySetResult(true));
                while (!disconnected.Task.IsCompleted && !ct.IsCancellationRequested)
                {
                    var winner = await Task.WhenAny(disconnected.Task, Task.Delay(TimeSpan.FromMilliseconds(1000), ct)).ConfigureAwait(false);
                    if (winner == disconnected.Task || ct.IsCancellationRequested) break;
                    await PollBatteryTickAsync().ConfigureAwait(false);
                    if (BlePollTickHookAsync is { } pollHook)
                        try { await pollHook().ConfigureAwait(false); } catch { }
                }

                try { if (ReferenceEquals(_device, dev)) BleDisconnectedHook?.Invoke(); } catch { }
                CleanupActiveDevice(dev, ns, ds, ancsSvc, session, OnStatusChanged);
                return true;
            }
            catch
            {
                try { ancsSvc?.Dispose(); } catch { }
                try { session?.Dispose(); } catch { }
                try { dev?.Dispose(); } catch { }
            }
        }
        return false;
    }

    async Task TrySubscribeBatteryAsync(BluetoothLEDevice dev)
    {
        GattDeviceService? batSvc = null;
        try
        {
            var batSvcRes = await dev.GetGattServicesForUuidAsync(AncsProtocol.BatteryServiceUuid, BluetoothCacheMode.Uncached);
            if (batSvcRes.Status != GattCommunicationStatus.Success || batSvcRes.Services.Count == 0) return;
            batSvc = batSvcRes.Services[0];
            var batChars = await batSvc.GetCharacteristicsForUuidAsync(AncsProtocol.BatteryLevelUuid, BluetoothCacheMode.Uncached);
            if (batChars.Status != GattCommunicationStatus.Success || batChars.Characteristics.Count == 0)
            {
                try { batSvc.Dispose(); } catch { }
                return;
            }
            // Keep Battery Service alive until CleanupActiveDevice so child characteristics continue delivering notifications & uncached reads.
            _batteryService = batSvc;
            var bat = batChars.Characteristics[0];
            _batteryLevel = bat;

            var read = await bat.ReadValueAsync(BluetoothCacheMode.Uncached);
            if (read.Status == GattCommunicationStatus.Success && read.Value is { Length: > 0 })
            {
                int pct = read.Value.ToArray()[0];
                if (pct is >= 0 and <= 100)
                {
                    BatteryPercent = pct;
                    Log?.Invoke($"iPhone battery: {BatteryPercent}%");
                }
            }

            bat.ValueChanged += OnBatteryValueChanged;
            try
            {
                await bat.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
            }
            catch { }

            var psChars = await batSvc.GetCharacteristicsForUuidAsync(AncsProtocol.BatteryPowerStateUuid, BluetoothCacheMode.Uncached);
            if (psChars.Status == GattCommunicationStatus.Success && psChars.Characteristics.Count > 0)
            {
                var ps = psChars.Characteristics[0];
                _batteryPowerState = ps;
                var psRead = await ps.ReadValueAsync(BluetoothCacheMode.Uncached);
                if (psRead.Status == GattCommunicationStatus.Success && psRead.Value is { Length: > 0 })
                    ParseBatteryPowerState(psRead.Value.ToArray()[0]);
                ps.ValueChanged += OnBatteryPowerStateChanged;
                try
                {
                    await ps.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify);
                }
                catch { }
            }

            // Also check BLE Battery Service 1.1 BatteryLevelStatus (0x2A1B) if exposed
            var blsChars = await batSvc.GetCharacteristicsForUuidAsync(AncsProtocol.BatteryLevelStatusUuid, BluetoothCacheMode.Uncached);
            if (blsChars.Status == GattCommunicationStatus.Success && blsChars.Characteristics.Count > 0)
            {
                var bls = blsChars.Characteristics[0];
                _batteryLevelStatus = bls;
                var blsRead = await bls.ReadValueAsync(BluetoothCacheMode.Uncached);
                if (blsRead.Status == GattCommunicationStatus.Success && blsRead.Value is { Length: >= 3 })
                    ParseBatteryLevelStatus(blsRead.Value.ToArray());
                bls.ValueChanged += OnBatteryLevelStatusChanged;
                try
                {
                    await bls.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify);
                }
                catch { }
            }
        }
        catch
        {
            if (_batteryService is null)
            {
                try { batSvc?.Dispose(); } catch { }
            }
        }

        try
        {
            var disRes = await dev.GetGattServicesForUuidAsync(AncsProtocol.DeviceInfoServiceUuid, BluetoothCacheMode.Uncached);
            if (disRes.Status == GattCommunicationStatus.Success && disRes.Services.Count > 0)
            {
                using var svc = disRes.Services[0];
                ModelNumber = await ReadGattTextAsync(svc, AncsProtocol.ModelNumberUuid);
                ManufacturerName = await ReadGattTextAsync(svc, AncsProtocol.ManufacturerUuid);
            }
        }
        catch { }
    }

    static async Task<string> ReadGattTextAsync(GattDeviceService svc, Guid charUuid)
    {
        try
        {
            var chars = await svc.GetCharacteristicsForUuidAsync(charUuid, BluetoothCacheMode.Uncached);
            if (chars.Status != GattCommunicationStatus.Success || chars.Characteristics.Count == 0) return "";
            var val = await chars.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
            if (val.Status != GattCommunicationStatus.Success || val.Value is null || val.Value.Length == 0) return "";
            return Encoding.UTF8.GetString(val.Value.ToArray()).Trim('\0', ' ');
        }
        catch { return ""; }
    }

    void OnBatteryValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = args.CharacteristicValue?.ToArray();
        if (bytes is { Length: > 0 } && bytes[0] <= 100)
        {
            BatteryPercent = bytes[0];
            DeviceInfoChanged?.Invoke();
        }
    }

    void OnBatteryPowerStateChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = args.CharacteristicValue?.ToArray();
        if (bytes is { Length: > 0 })
        {
            ParseBatteryPowerState(bytes[0]);
            DeviceInfoChanged?.Invoke();
        }
    }

    void OnBatteryLevelStatusChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = args.CharacteristicValue?.ToArray();
        if (bytes is { Length: >= 3 })
        {
            ParseBatteryLevelStatus(bytes);
            DeviceInfoChanged?.Invoke();
        }
    }

    void ParseBatteryPowerState(byte raw)
    {
        var parsed = ParseBatteryPowerStateCharging(raw);
        if (parsed.HasValue) HardwareIsCharging = parsed;
    }

    public static bool? ParseBatteryPowerStateCharging(byte raw)
    {
        int chargingBits = (raw >> 4) & 0x03;
        return chargingBits switch
        {
            0x03 => true,
            0x02 or 0x01 => false,
            _ => null,
        };
    }

    void ParseBatteryLevelStatus(byte[] raw)
    {
        var parsed = ParseBatteryLevelStatusCharging(raw);
        if (parsed.HasValue) HardwareIsCharging = parsed;
    }

    public static bool? ParseBatteryLevelStatusCharging(byte[] raw)
    {
        if (raw is null || raw.Length < 3) return null;
        // GATT Battery Level Status (0x2A1B): bytes 1..2 Power State:
        // bit 1..2 Wired External Power (1=Yes, 0=No), bit 3..4 Wireless External Power (1=Yes, 0=No),
        // bit 5..6 Battery Charge State (1=Charging, 2=Discharging/Active, 3=Discharging/Inactive Not Charging).
        ushort ps = (ushort)(raw[1] | (raw[2] << 8));
        int wired = (ps >> 1) & 0x03;
        int wireless = (ps >> 3) & 0x03;
        int chargeState = (ps >> 5) & 0x03;
        if (chargeState == 1 || wired == 1 || wireless == 1) return true;
        if (chargeState is 2 or 3 || (wired == 0 && wireless == 0)) return false;
        return null;
    }

    async Task PollBatteryTickAsync()
    {
        try
        {
            bool changed = false;
            if (_batteryLevel is { } bat)
            {
                var read = await bat.ReadValueAsync(BluetoothCacheMode.Uncached);
                if (read.Status == GattCommunicationStatus.Success && read.Value is { Length: > 0 })
                {
                    int pct = read.Value.ToArray()[0];
                    if (pct is >= 0 and <= 100 && pct != BatteryPercent)
                    {
                        BatteryPercent = pct;
                        Log?.Invoke($"iPhone battery: {pct}%");
                        changed = true;
                    }
                }
            }
            if (_batteryPowerState is { } ps)
            {
                var prevC = HardwareIsCharging;
                var psRead = await ps.ReadValueAsync(BluetoothCacheMode.Uncached);
                if (psRead.Status == GattCommunicationStatus.Success && psRead.Value is { Length: > 0 })
                    ParseBatteryPowerState(psRead.Value.ToArray()[0]);
                if (prevC != HardwareIsCharging) changed = true;
            }
            if (_batteryLevelStatus is { } bls)
            {
                var prevC = HardwareIsCharging;
                var blsRead = await bls.ReadValueAsync(BluetoothCacheMode.Uncached);
                if (blsRead.Status == GattCommunicationStatus.Success && blsRead.Value is { Length: >= 3 })
                    ParseBatteryLevelStatus(blsRead.Value.ToArray());
                if (prevC != HardwareIsCharging) changed = true;
            }
            if (changed) DeviceInfoChanged?.Invoke();
        }
        catch { }
    }

    void OnNotificationSourceValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var raw = args.CharacteristicValue?.ToArray();
        if (raw is null) return;
        var header = AncsProtocol.ParseNotificationSource(raw);
        if (header is null) return;

        if (!header.Value.IsPreExisting || header.Value.EventId == AncsProtocol.EventRemoved)
        {
            var callUpdate = _callTracker.OnNotification(header.Value, string.IsNullOrWhiteSpace(ConnectedDeviceName) ? "iPhone" : ConnectedDeviceName);
            if (callUpdate is not null)
                CallStateChanged?.Invoke(callUpdate);
        }

        if (header.Value.EventId == AncsProtocol.EventRemoved)
        {
            lock (_liveHeaders) _liveHeaders.Remove(header.Value.Uid);
            NotificationRemoved?.Invoke(header.Value.Uid);
            return;
        }
        if (header.Value.EventId == AncsProtocol.EventModified && header.Value.IsPreExisting)
            return;

        Log?.Invoke($"ANCS NS uid={header.Value.Uid} ev={header.Value.EventId} cat={header.Value.CategoryId} flags=0x{header.Value.Flags:X2}");
        lock (_liveHeaders)
        {
            if (_liveHeaders.Count > 64) _liveHeaders.Clear();
            _liveHeaders[header.Value.Uid] = header.Value;
        }
        _ = FetchAttributesAsync(header.Value.Uid, header.Value.Flags);
    }

    void OnDataSourceValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var raw = args.CharacteristicValue?.ToArray();
        if (raw is null) return;
        var details = _assembler.Feed(raw);
        if (details is null) return;

        AncsNotificationHeader? hdr = null;
        lock (_liveHeaders)
        {
            if (_liveHeaders.TryGetValue(details.Uid, out var found))
                hdr = found;
        }

        var callUpdate = _callTracker.OnDetails(details);
        if (callUpdate is not null)
        {
            CallStateChanged?.Invoke(callUpdate);
            return;
        }

        byte cat = hdr?.CategoryId ?? 0;
        if (cat is AncsProtocol.CatIncomingCall or AncsProtocol.CatActiveCall)
            return;

        var appName = FriendlyAppName(details.AppId);
        bool isMsg = cat == 4 /* Social */ ||
                     details.AppId.Contains("MobileSMS", StringComparison.OrdinalIgnoreCase) ||
                     details.AppId.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase) ||
                     details.AppId.Contains("Telegraph", StringComparison.OrdinalIgnoreCase) ||
                     details.AppId.Contains("discord", StringComparison.OrdinalIgnoreCase) ||
                     details.AppId.Contains("messenger", StringComparison.OrdinalIgnoreCase);

        var textBody = !string.IsNullOrWhiteSpace(details.Message) ? details.Message.Trim() : details.Subtitle.Trim();
        Log?.Invoke($"ANCS notif app={appName} title={details.Title} msg={isMsg}");
        NotificationReceived?.Invoke(new AncsPhoneNotification(
            details.Uid,
            cat,
            details.AppId,
            appName,
            string.IsNullOrWhiteSpace(details.Title) ? appName : details.Title.Trim(),
            details.Subtitle.Trim(),
            textBody,
            isMsg,
            DateTimeOffset.UtcNow,
            hdr?.IsPreExisting ?? false,
            hdr?.IsSilent ?? false));
    }

    public static string FriendlyAppName(string? bundleId) => (bundleId ?? "") switch
    {
        "com.apple.MobileSMS" => "Messages",
        "com.apple.mobilephone" => "Phone",
        "com.apple.mobilemail" => "Mail",
        "com.apple.mobilecal" => "Calendar",
        "net.whatsapp.WhatsApp" => "WhatsApp",
        "ph.telegra.Telegraph" => "Telegram",
        "com.burbn.instagram" => "Instagram",
        "com.facebook.Facebook" => "Facebook",
        "com.hammerandchisel.discord" => "Discord",
        "com.tinyspeck.chatlyio" => "Slack",
        "com.google.Gmail" or "com.gmail.ios" => "Gmail",
        "com.microsoft.Office.Outlook" => "Outlook",
        "com.apple.facetime" => "FaceTime",
        _ when !string.IsNullOrWhiteSpace(bundleId) =>
            bundleId.Split('.').LastOrDefault(s => s.Length > 2) is { } part
                ? char.ToUpperInvariant(part[0]) + part[1..]
                : "iPhone",
        _ => "iPhone",
    };

    async Task FetchAttributesAsync(uint uid, byte flags)
    {
        var cp = _controlPoint;
        if (cp is null) return;
        var (payload, expected) = AncsProtocol.BuildGetAttributes(uid, flags);
        _assembler.Expect(uid, expected);
        await _cpLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await cp.WriteValueAsync(payload.AsBuffer(), GattWriteOption.WriteWithResponse);
        }
        catch { }
        finally
        {
            _cpLock.Release();
        }
    }

    void CleanupActiveDevice(
        BluetoothLEDevice dev,
        GattCharacteristic ns,
        GattCharacteristic ds,
        GattDeviceService ancsSvc,
        GattSession? session,
        Windows.Foundation.TypedEventHandler<BluetoothLEDevice, object> statusHandler)
    {
        try { ns.ValueChanged -= OnNotificationSourceValueChanged; } catch { }
        try { ds.ValueChanged -= OnDataSourceValueChanged; } catch { }
        try { dev.ConnectionStatusChanged -= statusHandler; } catch { }
        try { ancsSvc.Dispose(); } catch { }
        try { session?.Dispose(); } catch { }
        try { dev.Dispose(); } catch { }

        if (!ReferenceEquals(_device, dev))
            return;

        IsConnected = false;
        ConnectedBluetoothAddress = 0;
        BatteryPercent = null;
        HardwareIsCharging = null;
        try { if (_batteryLevel is not null) _batteryLevel.ValueChanged -= OnBatteryValueChanged; } catch { }
        try { if (_batteryPowerState is not null) _batteryPowerState.ValueChanged -= OnBatteryPowerStateChanged; } catch { }
        try { if (_batteryLevelStatus is not null) _batteryLevelStatus.ValueChanged -= OnBatteryLevelStatusChanged; } catch { }
        try { _batteryService?.Dispose(); } catch { }
        _device = null;
        _gattSession = null;
        _controlPoint = null;
        _notificationSource = null;
        _dataSource = null;
        _batteryService = null;
        _batteryLevel = null;
        _batteryPowerState = null;
        _batteryLevelStatus = null;
        DeviceInfoChanged?.Invoke();
    }

    public void Dispose()
    {
        CancellationTokenSource? old;
        lock (_gate)
        {
            old = _cts;
            _cts = null;
            _runGeneration++;
        }
        try { old?.Cancel(); } catch { }
    }
}
