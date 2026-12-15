using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;

namespace AiroSharePlay.Core;

public enum AmsRemoteCommand : byte
{
    Play = 0,
    Pause = 1,
    TogglePlayPause = 2,
    NextTrack = 3,
    PreviousTrack = 4,
    VolumeUp = 5,
    VolumeDown = 6,
}

public readonly record struct AmsEntityUpdate(
    byte EntityId,
    byte AttributeId,
    bool IsTruncated,
    string Value);

public sealed record BluetoothMediaSnapshot(
    bool HasPhoneMedia,
    bool IsPlaying,
    string Title,
    string Artist,
    string Album,
    string PlayerName,
    string DeviceName,
    bool HasAmsConnection,
    bool CanStreamAudioToPc,
    bool IsStreamingAudioToPc,
    string AudioStatus,
    string ActiveSource)
{
    public static readonly BluetoothMediaSnapshot Empty =
        new(false, false, "", "", "", "", "", false, false, false, "", "Bluetooth");
}

/// <summary>
/// Pure Apple Media Service (AMS) BLE GATT protocol constants & packet helpers.
/// Service UUID: 89D3502B-0F36-433A-8EF4-C502AD55F8DC
/// </summary>
public static class AmsProtocol
{
    public static readonly Guid AmsServiceUuid = new("89d3502b-0f36-433a-8ef4-c502ad55f8dc");
    public static readonly Guid RemoteCommandUuid = new("9b3c81d8-57b1-4a8a-b8df-0e56f7ca51c2");
    public static readonly Guid EntityUpdateUuid = new("2f7cabce-808d-411f-9a0c-bb92ba96c102");
    public static readonly Guid EntityAttributeUuid = new("c6b2f38c-23ab-46d8-a6ab-a3a870bbd5d7");

    public const byte EntityPlayer = 0;
    public const byte EntityQueue = 1;
    public const byte EntityTrack = 2;

    public const byte PlayerAttrName = 0;
    public const byte PlayerAttrPlaybackInfo = 1;
    public const byte PlayerAttrVolume = 2;

    public const byte TrackAttrArtist = 0;
    public const byte TrackAttrAlbum = 1;
    public const byte TrackAttrTitle = 2;
    public const byte TrackAttrDuration = 3;

    public const byte FlagTruncated = 1 << 0;

    public static byte[] BuildSubscribeEntity(byte entityId, params byte[] attributeIds)
    {
        var buf = new byte[1 + attributeIds.Length];
        buf[0] = entityId;
        Buffer.BlockCopy(attributeIds, 0, buf, 1, attributeIds.Length);
        return buf;
    }

    public static AmsEntityUpdate? ParseEntityUpdate(byte[]? raw)
    {
        if (raw is null || raw.Length < 3) return null;
        byte entityId = raw[0];
        byte attrId = raw[1];
        bool truncated = (raw[2] & FlagTruncated) != 0;
        string val = raw.Length > 3 ? Encoding.UTF8.GetString(raw, 3, raw.Length - 3).TrimEnd('\0') : "";
        return new AmsEntityUpdate(entityId, attrId, truncated, val);
    }

    public static (bool IsPlaying, double PlaybackRate, double ElapsedSeconds) ParsePlaybackInfo(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (false, 0, 0);
        var parts = raw.Split(',');
        // PlaybackState: "0" Paused, "1" Playing, "2" Rewinding, "3" FastForwarding
        bool playing = parts.Length > 0 && parts[0].Trim() == "1";
        double rate = parts.Length > 1 && double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : (playing ? 1.0 : 0.0);
        double elapsed = parts.Length > 2 && double.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out var e) ? e : 0;
        return (playing, rate, elapsed);
    }
}

/// <summary>
/// Cross-platform phone media bridge:
/// 1. Apple iPhone: live Apple Media Service (AMS over BLE GATT) for track metadata & remote controls without audio rerouting.
/// 2. Android &amp; iPhone: Windows AudioPlaybackConnection (Bluetooth A2DP Sink + AVRCP) to stream phone music to PC speakers &amp; control playback.
/// 3. Companion REST (/api/media): optional Android now-playing metadata sync when not using A2DP.
/// </summary>
public sealed class BluetoothPhoneMediaService : IDisposable
{
    readonly object _gate = new();
    readonly SemaphoreSlim _cmdLock = new(1, 1);

    GattDeviceService? _amsSvc;
    GattCharacteristic? _remoteCmd;
    GattCharacteristic? _entityUpdate;
    GattCharacteristic? _entityAttr;

    AudioPlaybackConnection? _audioConn;
    string _audioConnEndpointId = "";
    string _audioSinkId = "";
    string _audioSinkName = "";
    bool _audioStreaming;
    string _audioStatus = "";

    bool _hasAms;
    string _amsDeviceName = "";
    string _playerName = "";
    bool _amsPlaying;
    string _trackTitle = "";
    string _trackArtist = "";
    string _trackAlbum = "";

    string _extDeviceName = "";
    string _extTitle = "";
    string _extArtist = "";
    string _extApp = "";
    bool _extPlaying;
    DateTime _extUpdatedUtc = DateTime.MinValue;

    public event Action? Changed;

    public BluetoothMediaSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                bool extFresh = _extUpdatedUtc != DateTime.MinValue && (DateTime.UtcNow - _extUpdatedUtc) < TimeSpan.FromMinutes(15);
                if (_hasAms && (!string.IsNullOrWhiteSpace(_trackTitle) || _amsPlaying))
                {
                    return new BluetoothMediaSnapshot(
                        HasPhoneMedia: true,
                        IsPlaying: _amsPlaying,
                        Title: _trackTitle,
                        Artist: _trackArtist,
                        Album: _trackAlbum,
                        PlayerName: string.IsNullOrWhiteSpace(_playerName) ? "Apple Music" : _playerName,
                        DeviceName: string.IsNullOrWhiteSpace(_amsDeviceName) ? "iPhone" : _amsDeviceName,
                        HasAmsConnection: true,
                        CanStreamAudioToPc: !string.IsNullOrEmpty(_audioSinkId),
                        IsStreamingAudioToPc: _audioStreaming,
                        AudioStatus: _audioStatus,
                        ActiveSource: "AMS");
                }

                if (extFresh && (!string.IsNullOrWhiteSpace(_extTitle) || _extPlaying))
                {
                    return new BluetoothMediaSnapshot(
                        HasPhoneMedia: true,
                        IsPlaying: _extPlaying,
                        Title: _extTitle,
                        Artist: _extArtist,
                        Album: "",
                        PlayerName: string.IsNullOrWhiteSpace(_extApp) ? "Phone" : _extApp,
                        DeviceName: string.IsNullOrWhiteSpace(_extDeviceName) ? "Android" : _extDeviceName,
                        HasAmsConnection: false,
                        CanStreamAudioToPc: !string.IsNullOrEmpty(_audioSinkId),
                        IsStreamingAudioToPc: _audioStreaming,
                        AudioStatus: _audioStatus,
                        ActiveSource: "Companion");
                }

                bool hasSink = !string.IsNullOrEmpty(_audioSinkId);
                return new BluetoothMediaSnapshot(
                    HasPhoneMedia: _audioStreaming,
                    IsPlaying: _audioStreaming,
                    Title: _audioStreaming ? $"Streaming from {(_audioSinkName.Length > 0 ? _audioSinkName : "Phone")}" : "",
                    Artist: _audioStreaming ? "Bluetooth Audio Sink" : "",
                    Album: "",
                    PlayerName: "Bluetooth Audio",
                    DeviceName: _audioSinkName,
                    HasAmsConnection: _hasAms,
                    CanStreamAudioToPc: hasSink,
                    IsStreamingAudioToPc: _audioStreaming,
                    AudioStatus: _audioStatus,
                    ActiveSource: _audioStreaming ? "A2DP" : "None");
            }
        }
    }

    public async Task AttachBleDeviceAsync(BluetoothLEDevice dev, CancellationToken ct)
    {
        DetachBleDevice(raiseEvent: false);
        try
        {
            var svcRes = await dev.GetGattServicesForUuidAsync(AmsProtocol.AmsServiceUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
            if (svcRes.Status != GattCommunicationStatus.Success || svcRes.Services.Count == 0)
                svcRes = await dev.GetGattServicesForUuidAsync(AmsProtocol.AmsServiceUuid, BluetoothCacheMode.Cached).AsTask(ct).ConfigureAwait(false);
            if (svcRes.Status != GattCommunicationStatus.Success || svcRes.Services.Count == 0)
            {
                AppLogger.Write("media", $"AMS unavailable on {dev.Name}: status={svcRes.Status}");
                return;
            }

            var svc = svcRes.Services[0];
            var rcRes = await svc.GetCharacteristicsForUuidAsync(AmsProtocol.RemoteCommandUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
            var euRes = await svc.GetCharacteristicsForUuidAsync(AmsProtocol.EntityUpdateUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
            var eaRes = await svc.GetCharacteristicsForUuidAsync(AmsProtocol.EntityAttributeUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);

            if (rcRes.Characteristics.Count == 0 || euRes.Characteristics.Count == 0)
            {
                rcRes = await svc.GetCharacteristicsForUuidAsync(AmsProtocol.RemoteCommandUuid, BluetoothCacheMode.Cached).AsTask(ct).ConfigureAwait(false);
                euRes = await svc.GetCharacteristicsForUuidAsync(AmsProtocol.EntityUpdateUuid, BluetoothCacheMode.Cached).AsTask(ct).ConfigureAwait(false);
                eaRes = await svc.GetCharacteristicsForUuidAsync(AmsProtocol.EntityAttributeUuid, BluetoothCacheMode.Cached).AsTask(ct).ConfigureAwait(false);
            }

            var rc = rcRes.Characteristics.FirstOrDefault();
            var eu = euRes.Characteristics.FirstOrDefault();
            var ea = eaRes.Characteristics.FirstOrDefault();
            if (rc is null || eu is null)
            {
                AppLogger.Write("media", $"AMS chars missing on {dev.Name}");
                svc.Dispose();
                return;
            }

            eu.ValueChanged += OnEntityUpdateValueChanged;
            var euSub = await eu.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct).ConfigureAwait(false);
            if (euSub != GattCommunicationStatus.Success)
            {
                eu.ValueChanged -= OnEntityUpdateValueChanged;
                svc.Dispose();
                AppLogger.Write("media", $"AMS EntityUpdate Notify failed: {euSub}");
                return;
            }

            try
            {
                await rc.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct).ConfigureAwait(false);
            }
            catch { }

            lock (_gate)
            {
                _amsSvc = svc;
                _remoteCmd = rc;
                _entityUpdate = eu;
                _entityAttr = ea;
                _hasAms = true;
                _amsDeviceName = dev.Name ?? "iPhone";
            }

            // Subscribe to Player (Name, PlaybackInfo) and Track (Artist, Album, Title)
            var stP = await eu.WriteValueAsync(
                AmsProtocol.BuildSubscribeEntity(AmsProtocol.EntityPlayer, AmsProtocol.PlayerAttrName, AmsProtocol.PlayerAttrPlaybackInfo).AsBuffer(),
                GattWriteOption.WriteWithResponse).AsTask(ct).ConfigureAwait(false);
            await Task.Delay(80, ct).ConfigureAwait(false);
            var stT = await eu.WriteValueAsync(
                AmsProtocol.BuildSubscribeEntity(AmsProtocol.EntityTrack, AmsProtocol.TrackAttrArtist, AmsProtocol.TrackAttrAlbum, AmsProtocol.TrackAttrTitle).AsBuffer(),
                GattWriteOption.WriteWithResponse).AsTask(ct).ConfigureAwait(false);

            AppLogger.Write("media", $"AMS connected to {_amsDeviceName} (subPlayer={stP}, subTrack={stT}, hasEA={ea is not null})");
            await RefreshTrackAttributesAsync(includePlayer: true).ConfigureAwait(false);
            Changed?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Write("media", $"AMS attach failed: {ex.Message}");
        }
    }

    public void DetachBleDevice(bool raiseEvent = true)
    {
        GattCharacteristic? eu;
        GattDeviceService? svc;
        lock (_gate)
        {
            eu = _entityUpdate;
            svc = _amsSvc;
            _entityUpdate = null;
            _remoteCmd = null;
            _entityAttr = null;
            _amsSvc = null;
            _hasAms = false;
            _amsPlaying = false;
            _trackTitle = "";
            _trackArtist = "";
            _trackAlbum = "";
            _playerName = "";
        }
        if (eu is not null)
        {
            try { eu.ValueChanged -= OnEntityUpdateValueChanged; } catch { }
        }
        try { svc?.Dispose(); } catch { }
        if (raiseEvent) Changed?.Invoke();
    }

    void OnEntityUpdateValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var raw = args.CharacteristicValue?.ToArray();
        var upd = AmsProtocol.ParseEntityUpdate(raw);
        if (upd is null) return;

        var u = upd.Value;
        AppLogger.Write("media", $"AMS eu ent={u.EntityId} attr={u.AttributeId} trunc={u.IsTruncated} val='{u.Value}'");
        ApplyEntityUpdate(u.EntityId, u.AttributeId, u.Value);

        if (u.IsTruncated)
            _ = FetchFullAttributeAsync(u.EntityId, u.AttributeId);

        if (u.EntityId == AmsProtocol.EntityPlayer)
            _ = RefreshTrackAfterDelayAsync();
    }

    async Task RefreshTrackAfterDelayAsync()
    {
        try
        {
            await Task.Delay(400).ConfigureAwait(false);
            await RefreshTrackAttributesAsync(includePlayer: false).ConfigureAwait(false);
        }
        catch { }
    }

    public async Task PollTickAsync()
    {
        bool needTrack;
        lock (_gate)
            needTrack = _hasAms && _entityAttr is not null && _amsPlaying && string.IsNullOrWhiteSpace(_trackTitle);
        if (needTrack)
            await RefreshTrackAttributesAsync(includePlayer: false).ConfigureAwait(false);
    }

    async Task RefreshTrackAttributesAsync(bool includePlayer)
    {
        if (includePlayer)
        {
            await FetchFullAttributeAsync(AmsProtocol.EntityPlayer, AmsProtocol.PlayerAttrName).ConfigureAwait(false);
            await FetchFullAttributeAsync(AmsProtocol.EntityPlayer, AmsProtocol.PlayerAttrPlaybackInfo).ConfigureAwait(false);
        }
        await FetchFullAttributeAsync(AmsProtocol.EntityTrack, AmsProtocol.TrackAttrTitle).ConfigureAwait(false);
        await FetchFullAttributeAsync(AmsProtocol.EntityTrack, AmsProtocol.TrackAttrArtist).ConfigureAwait(false);
        await FetchFullAttributeAsync(AmsProtocol.EntityTrack, AmsProtocol.TrackAttrAlbum).ConfigureAwait(false);
    }

    async Task FetchFullAttributeAsync(byte entityId, byte attrId)
    {
        GattCharacteristic? ea;
        lock (_gate) ea = _entityAttr;
        if (ea is null) return;
        await _cmdLock.WaitAsync().ConfigureAwait(false);
        try
        {
            byte[] req = [entityId, attrId];
            var wr = await ea.WriteValueAsync(req.AsBuffer(), GattWriteOption.WriteWithResponse).AsTask().ConfigureAwait(false);
            if (wr != GattCommunicationStatus.Success)
            {
                AppLogger.Write("media", $"AMS ea write ent={entityId} attr={attrId} -> {wr}");
                return;
            }
            await Task.Delay(40).ConfigureAwait(false);
            var rd = await ea.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
            if (rd.Status == GattCommunicationStatus.Success && rd.Value is { Length: > 0 })
            {
                var full = Encoding.UTF8.GetString(rd.Value.ToArray()).TrimEnd('\0');
                AppLogger.Write("media", $"AMS ea read ent={entityId} attr={attrId} -> '{full}'");
                ApplyEntityUpdate(entityId, attrId, full);
            }
            else if (entityId == AmsProtocol.EntityTrack && attrId == AmsProtocol.TrackAttrTitle)
            {
                AppLogger.Write("media", $"AMS ea empty ent={entityId} attr={attrId} status={rd.Status} len={rd.Value?.Length ?? 0}");
            }
        }
        catch { }
        finally { _cmdLock.Release(); }
    }

    void ApplyEntityUpdate(byte entityId, byte attrId, string value)
    {
        bool changed = false;
        lock (_gate)
        {
            if (entityId == AmsProtocol.EntityPlayer)
            {
                if (attrId == AmsProtocol.PlayerAttrName && _playerName != value)
                {
                    _playerName = value;
                    changed = true;
                }
                else if (attrId == AmsProtocol.PlayerAttrPlaybackInfo)
                {
                    var (playing, _, _) = AmsProtocol.ParsePlaybackInfo(value);
                    if (_amsPlaying != playing)
                    {
                        _amsPlaying = playing;
                        changed = true;
                    }
                }
            }
            else if (entityId == AmsProtocol.EntityTrack)
            {
                // Avoid blanking an already-loaded title with empty transient updates while switching videos
                if (attrId == AmsProtocol.TrackAttrTitle && _trackTitle != value && (!string.IsNullOrWhiteSpace(value) || !_amsPlaying))
                {
                    _trackTitle = value;
                    changed = true;
                }
                else if (attrId == AmsProtocol.TrackAttrArtist && _trackArtist != value)
                {
                    _trackArtist = value;
                    changed = true;
                }
                else if (attrId == AmsProtocol.TrackAttrAlbum && _trackAlbum != value)
                {
                    _trackAlbum = value;
                    changed = true;
                }
            }
        }
        if (changed) Changed?.Invoke();
    }

    public async Task<bool> SendAmsCommandAsync(AmsRemoteCommand cmd)
    {
        GattCharacteristic? rc;
        lock (_gate) rc = _remoteCmd;
        if (rc is null) return false;

        await _cmdLock.WaitAsync().ConfigureAwait(false);
        try
        {
            byte[] buf = [(byte)cmd];
            var st = await rc.WriteValueAsync(buf.AsBuffer(), GattWriteOption.WriteWithResponse).AsTask().ConfigureAwait(false);
            return st == GattCommunicationStatus.Success;
        }
        catch (Exception ex)
        {
            AppLogger.Write("media", $"AMS cmd {cmd} failed: {ex.Message}");
            return false;
        }
        finally { _cmdLock.Release(); }
    }

    public void UpdateExternalMobileMedia(string deviceName, string title, string artist, string appName, bool isPlaying)
    {
        lock (_gate)
        {
            _extDeviceName = deviceName?.Trim() ?? "";
            _extTitle = title?.Trim() ?? "";
            _extArtist = artist?.Trim() ?? "";
            _extApp = appName?.Trim() ?? "";
            _extPlaying = isPlaying;
            _extUpdatedUtc = DateTime.UtcNow;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Refreshes available Bluetooth AudioPlaybackConnection (A2DP Sink) endpoints for connected Android &amp; iPhone devices.
    /// </summary>
    public async Task RefreshAudioSinkAvailabilityAsync(IEnumerable<BluetoothDeviceItem> connectedPhones, CancellationToken ct = default)
    {
        try
        {
            var sel = AudioPlaybackConnection.GetDeviceSelector();
            var list = await DeviceInformation.FindAllAsync(sel).AsTask(ct).ConfigureAwait(false);
            var phoneNames = connectedPhones.Where(p => p.Connected).Select(p => p.Name).ToList();

            string matchedId = "";
            string matchedName = "";
            if (list is { Count: > 0 })
            {
                var best = list.FirstOrDefault(d =>
                    phoneNames.Any(pn =>
                        string.Equals(BluetoothHubService.NormalizeBtKey(d.Name), BluetoothHubService.NormalizeBtKey(pn), StringComparison.OrdinalIgnoreCase)));
                best ??= phoneNames.Count > 0 ? list.FirstOrDefault() : null;
                if (best is not null)
                {
                    matchedId = best.Id;
                    matchedName = best.Name ?? "Phone";
                }
            }

            bool dropActiveConn = false;
            lock (_gate)
            {
                _audioSinkId = matchedId;
                _audioSinkName = matchedName;
                if (string.IsNullOrEmpty(matchedId) && _audioConn is not null)
                    dropActiveConn = true;
            }
            if (dropActiveConn)
                CloseAudioStream();
            else
                Changed?.Invoke();
        }
        catch { }
    }

    public async Task<(bool Ok, string Status)> ToggleAudioStreamToPcAsync(bool enable)
    {
        if (!enable)
        {
            CloseAudioStream();
            return (true, "Phone audio disconnected from PC speakers");
        }

        string id;
        string name;
        lock (_gate)
        {
            id = _audioSinkId;
            name = _audioSinkName;
            if (_audioConn is not null && _audioConnEndpointId == id && _audioStreaming)
                return (true, $"Streaming audio from {name}");
        }

        if (string.IsNullOrEmpty(id))
            return (false, "Connect an Android or iPhone over Bluetooth first");

        CloseAudioStream();

        try
        {
            var conn = AudioPlaybackConnection.TryCreateFromId(id);
            if (conn is null)
                return (false, "Windows Bluetooth Audio Sink unavailable for this phone");

            conn.StateChanged += OnAudioConnStateChanged;
            await conn.StartAsync().AsTask().ConfigureAwait(false);
            var openRes = await conn.OpenAsync().AsTask().ConfigureAwait(false);
            if (openRes.Status != AudioPlaybackConnectionOpenResultStatus.Success)
            {
                conn.StateChanged -= OnAudioConnStateChanged;
                conn.Dispose();
                var errMsg = $"Phone Audio failed ({openRes.Status})";
                lock (_gate) { _audioStatus = errMsg; _audioStreaming = false; }
                Changed?.Invoke();
                return (false, errMsg);
            }

            lock (_gate)
            {
                _audioConn = conn;
                _audioConnEndpointId = id;
                _audioStreaming = conn.State == AudioPlaybackConnectionState.Opened;
                _audioStatus = _audioStreaming ? $"Streaming audio from {name}" : "Ready";
            }
            Changed?.Invoke();
            return (true, _audioStatus);
        }
        catch (Exception ex)
        {
            AppLogger.Write("media", $"AudioPlaybackConnection open failed: {ex.Message}");
            lock (_gate) { _audioStreaming = false; _audioStatus = $"Audio error: {ex.Message}"; }
            Changed?.Invoke();
            return (false, ex.Message);
        }
    }

    void OnAudioConnStateChanged(AudioPlaybackConnection sender, object _)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_audioConn, sender)) return;
            _audioStreaming = sender.State == AudioPlaybackConnectionState.Opened;
            _audioStatus = _audioStreaming ? $"Streaming audio from {_audioSinkName}" : "Audio stream paused";
        }
        Changed?.Invoke();
    }

    public void CloseAudioStream()
    {
        AudioPlaybackConnection? prev;
        lock (_gate)
        {
            prev = _audioConn;
            _audioConn = null;
            _audioConnEndpointId = "";
            _audioStreaming = false;
            _audioStatus = "";
        }
        if (prev is not null)
        {
            try { prev.StateChanged -= OnAudioConnStateChanged; } catch { }
            try { prev.Dispose(); } catch { }
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        DetachBleDevice(raiseEvent: false);
        CloseAudioStream();
        _cmdLock.Dispose();
    }
}
