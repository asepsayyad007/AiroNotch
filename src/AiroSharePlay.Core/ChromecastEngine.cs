using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace AiroSharePlay.Core;

/// <summary>
/// Google Cast / Chromecast LAN receiver (mDNS _googlecast._tcp.local + CastV2 TLS 8009 + HTTP 8008 player/sender portal).
/// Enabled strictly when Android · Nearby Share mode is active and user turns Chromecast ON.
/// </summary>
public sealed class ChromecastEngine : IDisposable
{
    static readonly IPAddress MdnsGroup = IPAddress.Parse("224.0.0.251");
    const int MdnsPort = 5353;
    static readonly IPAddress SsdpGroup = IPAddress.Parse("239.255.255.250");
    const int SsdpPort = 1900;
    // 1x1 dark green PNG fallback for /setup/icon.png
    static readonly byte[] IconPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    readonly object _gate = new();
    readonly List<TcpClient> _clients = [];
    TcpListener? _tlsListener;
    TcpListener? _httpListener;
    TcpListener? _httpsListener;
    Socket? _mdnsSock;
    Socket? _ssdpSock;
    CancellationTokenSource? _cts;
    X509Certificate2? _cert;
    RSA? _rsaKey;
    string _certLanIp = "";

    string _configKey = "";
    string _deviceName = Environment.MachineName;
    string _deviceId = "";
    string _dlnaUuid = "";
    string _lanIp = "127.0.0.1";
    int _tlsPort = 8009;
    int _httpPort = 8008;
    int _httpsPort = 8010;
    double _volumeLevel = 0.85;
    bool _volumeMuted;

    string _activeSender = "";
    string _activeAppId = "";
    string _activeSessionId = "";
    string _activeMediaUrl = "";
    string _activeMediaTitle = "";
    string _activeMediaType = "";
    string _dlnaCurrentUri = "";
    string _dlnaMetaData = "";
    string _dlnaNextUri = "";
    string _dlnaNextMetaData = "";
    string _playerState = "IDLE"; // IDLE | PLAYING | PAUSED
    double _mediaPositionSec;
    double _mediaDurationSec;
    DateTime _mediaStartedUtc;
    long _seekSeq;
    static readonly HttpClient DlnaHeadProbe = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromMilliseconds(900),
    };
    byte[]? _lastWebFrameBytes;
    string _lastWebFrameType = "image/jpeg";
    byte[]? _uploadedMediaBytes;
    string? _uploadedMediaPath;
    long _uploadedMediaLength;
    string _uploadedMediaType = "application/octet-stream";
    long _stateSeq;
    bool _sessionOpen;
    readonly List<TaskCompletionSource<long>> _stateWaiters = [];

    public bool IsRunning => _tlsListener is not null && _cts is { IsCancellationRequested: false };
    public int TlsPort => _tlsPort;
    public int HttpPort => _httpPort;
    public int HttpsPort => _httpsPort;
    public string ActiveLanIp => _lanIp;
    public string? ViewerUrl => IsRunning ? $"http://127.0.0.1:{_httpPort}/cast?viewer=1" : null;
    public string? CompanionSenderUrl => IsRunning ? $"http://{_lanIp}:{_httpPort}/cast?sender=1" : null;
    public string? CompanionHttpsUrl => IsRunning && _httpsPort > 0 ? $"https://{_lanIp}:{_httpsPort}/cast?sender=1" : null;
    public string? ActiveDeviceName => string.IsNullOrWhiteSpace(_activeSender) ? null : _activeSender;

    public event Action<string>? Ready;
    public event Action<string, string, bool>? SessionOpened;
    public event Action<string, string, bool>? SessionUpdated;
    public event Action? SessionEnded;
    public event Action<string>? ReceiverError;
    public event Action<string>? Log;

    public void Apply(AppSettings s)
    {
        bool shouldRun = s.ChromecastEnabled && !s.AirDropEnabled && !s.AirPlayEnabled;

        lock (_gate)
        {
            if (!shouldRun)
            {
                StopLocked();
                return;
            }

            var ip = AirPlayEngine.FindPrimaryLanIpv4() ?? "127.0.0.1";
            var devName = string.IsNullOrWhiteSpace(s.DeviceName) ? Environment.MachineName : s.DeviceName.Trim();
            int wantPort = Math.Clamp(s.ChromecastPort, 1024, 65535);
            var key = $"{ip}|{devName}|{wantPort}";
            if (IsRunning && _configKey == key) return;

            StopLocked();

            _deviceName = devName;
            _lanIp = ip;
            _deviceId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"AiroCast:{s.ServiceId}:{devName}")))[..32].ToLowerInvariant();
            _dlnaUuid = DlnaRendererProtocol.FormatUpnpUuid(_deviceId);
            _configKey = key;

            try
            {
                EnsureCertificate(ip);
                _cts = new CancellationTokenSource();
                var token = _cts.Token;

                (_tlsListener, _tlsPort) = BindTcpWithFallback(wantPort);
                (_httpListener, _httpPort) = BindTcpWithFallback(wantPort == 8009 ? 8008 : wantPort - 1);
                (_httpsListener, _httpsPort) = BindTcpWithFallback(wantPort == 8009 ? 8010 : wantPort + 1);

                StartMdnsLocked(token);
                StartSsdpLocked(token);
                _ = Task.Run(() => AcceptTlsLoop(_tlsListener, token), token);
                _ = Task.Run(() => AcceptHttpLoop(_httpListener, isTls: false, token), token);
                _ = Task.Run(() => AcceptHttpLoop(_httpsListener, isTls: true, token), token);

                Log?.Invoke($"Chromecast receiver listening on {_lanIp}:{_tlsPort} (HTTP :{_httpPort}, HTTPS :{_httpsPort})");
                Ready?.Invoke(ViewerUrl!);
            }
            catch (Exception ex)
            {
                StopLocked();
                ReceiverError?.Invoke($"Chromecast receiver failed to start: {ex.Message}");
            }
        }
    }

    public void EndSession()
    {
        bool hadSession;
        lock (_gate)
        {
            hadSession = _sessionOpen || !string.IsNullOrEmpty(_activeSender) || !string.IsNullOrEmpty(_activeMediaUrl);
            _sessionOpen = false;
            _activeSender = "";
            _activeAppId = "";
            _activeSessionId = "";
            ResetMediaStateLocked();
            BumpStateSeqLocked();
            foreach (var c in _clients.ToList())
            {
                try { c.Close(); } catch { }
            }
            _clients.Clear();
        }
        if (hadSession) SessionEnded?.Invoke();
    }

    void BumpStateSeqLocked()
    {
        _stateSeq++;
        if (_stateWaiters.Count > 0)
        {
            foreach (var w in _stateWaiters)
                w.TrySetResult(_stateSeq);
            _stateWaiters.Clear();
        }
    }

    void ResetMediaStateLocked()
    {
        _activeMediaUrl = "";
        _activeMediaTitle = "";
        _activeMediaType = "";
        _dlnaCurrentUri = "";
        _dlnaMetaData = "";
        _dlnaNextUri = "";
        _dlnaNextMetaData = "";
        _playerState = "IDLE";
        _mediaPositionSec = 0;
        _mediaDurationSec = 0;
        _mediaStartedUtc = default;
        _lastWebFrameBytes = null;
        _uploadedMediaBytes = null;
        _uploadedMediaLength = 0;
        if (!string.IsNullOrEmpty(_uploadedMediaPath))
        {
            try { File.Delete(_uploadedMediaPath); } catch { }
            _uploadedMediaPath = null;
        }
    }

    static (TcpListener Listener, int Port) BindTcpWithFallback(int preferred)
    {
        try
        {
            var l = new TcpListener(IPAddress.Any, preferred) { ExclusiveAddressUse = true };
            l.Start();
            return (l, ((IPEndPoint)l.LocalEndpoint).Port);
        }
        catch
        {
            var l = new TcpListener(IPAddress.Any, 0) { ExclusiveAddressUse = true };
            l.Start();
            return (l, ((IPEndPoint)l.LocalEndpoint).Port);
        }
    }

    void EnsureCertificate(string lanIp)
    {
        if (_cert is not null && _rsaKey is not null && string.Equals(_certLanIp, lanIp, StringComparison.Ordinal)) return;
        _cert?.Dispose();
        _rsaKey?.Dispose();
        _rsaKey = RSA.Create(2048);
        var req = new CertificateRequest($"CN={_deviceName}", _rsaKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName($"{SettingsStore.SanitizeMdnsLabel(_deviceName)}-cast.local");
        san.AddIpAddress(IPAddress.Loopback);
        if (IPAddress.TryParse(lanIp, out var parsedIp)) san.AddIpAddress(parsedIp);
        req.CertificateExtensions.Add(san.Build());
        var created = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        // On Windows Schannel, export + re-import PFX so SslStream can read private key reliably.
        _cert = new X509Certificate2(created.Export(X509ContentType.Pfx));
        _certLanIp = lanIp;
    }

    // ------------------------------------------------------------------ CastV2 TLS Server

    async Task AcceptTlsLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleCastClientAsync(client, ct), ct);
        }
    }

    async Task HandleCastClientAsync(TcpClient client, CancellationToken ct)
    {
        lock (_gate) _clients.Add(client);
        var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "Android";
        try
        {
            using var net = client.GetStream();
            using var ssl = new SslStream(net, false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _cert!,
                ClientCertificateRequired = false,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, ct);

            while (!ct.IsCancellationRequested)
            {
                var msg = await ReadCastFrameAsync(ssl, ct);
                if (msg is null) break;
                await ProcessCastMessageAsync(ssl, msg, remote, ct);
            }
        }
        catch { }
        finally
        {
            lock (_gate) _clients.Remove(client);
            try { client.Dispose(); } catch { }
        }
    }

    async Task ProcessCastMessageAsync(Stream stream, CastProtoMsg msg, string remoteIp, CancellationToken ct)
    {
        switch (msg.Namespace)
        {
            case "urn:x-cast:com.google.cast.tp.deviceauth":
            {
                var payloadBytes = _rsaKey is not null && _cert is not null
                    ? BuildDeviceAuthResponse(_cert, _rsaKey, msg.PayloadBinary ?? [])
                    : [];
                await WriteCastFrameAsync(stream, new CastProtoMsg
                {
                    SourceId = msg.DestinationId,
                    DestinationId = msg.SourceId,
                    Namespace = msg.Namespace,
                    IsBinary = true,
                    PayloadBinary = payloadBytes,
                }, ct);
                break;
            }
            case "urn:x-cast:com.google.cast.tp.heartbeat":
            {
                if (msg.PayloadUtf8.Contains("PING", StringComparison.Ordinal))
                {
                    await WriteCastFrameAsync(stream, new CastProtoMsg
                    {
                        SourceId = msg.DestinationId,
                        DestinationId = msg.SourceId,
                        Namespace = msg.Namespace,
                        PayloadUtf8 = """{"type":"PONG"}""",
                    }, ct);
                }
                break;
            }
            case "urn:x-cast:com.google.cast.tp.connection":
            {
                if (msg.PayloadUtf8.Contains("CLOSE", StringComparison.Ordinal) &&
                    !string.IsNullOrEmpty(_activeSender) &&
                    msg.DestinationId == "receiver-0")
                {
                    EndSession();
                }
                break;
            }
            case "urn:x-cast:com.google.cast.receiver":
            {
                JsonObject? obj = null;
                try { obj = JsonNode.Parse(msg.PayloadUtf8) as JsonObject; } catch { }
                var type = (string?)obj?["type"] ?? "";
                int reqId = (int?)obj?["requestId"] ?? 0;

                if (type == "GET_APP_AVAILABILITY")
                {
                    var avail = new JsonObject();
                    if (obj?["appId"] is JsonArray ids)
                    {
                        foreach (var a in ids.OfType<JsonValue>())
                            avail[(string?)a ?? ""] = "APP_AVAILABLE";
                    }
                    var resp = new JsonObject
                    {
                        ["requestId"] = reqId,
                        ["responseType"] = "GET_APP_AVAILABILITY",
                        ["availability"] = avail,
                    };
                    await SendJsonAsync(stream, msg.DestinationId, msg.SourceId, msg.Namespace, resp, ct);
                }
                else if (type == "LAUNCH")
                {
                    var appId = (string?)obj?["appId"] ?? "CC1AD845";
                    lock (_gate)
                    {
                        ResetMediaStateLocked();
                        _activeAppId = appId;
                        _activeSessionId = Guid.NewGuid().ToString("D");
                        if (string.IsNullOrWhiteSpace(_activeSender)) _activeSender = $"Cast ({remoteIp})";
                        _sessionOpen = true;
                        BumpStateSeqLocked();
                    }
                    Log?.Invoke($"CastV2 LAUNCH app={appId} from {remoteIp}");
                    SessionOpened?.Invoke(ViewerUrl!, _activeSender, false);
                    await SendJsonAsync(stream, "receiver-0", msg.SourceId, msg.Namespace, BuildReceiverStatusJson(reqId), ct);
                }
                else if (type == "STOP")
                {
                    System.Text.Json.Nodes.JsonObject stopStatus;
                    lock (_gate)
                    {
                        _activeAppId = "";
                        _activeSessionId = "";
                        stopStatus = BuildReceiverStatusJson(reqId);
                    }
                    await SendJsonAsync(stream, "receiver-0", msg.SourceId, msg.Namespace, stopStatus, ct);
                    EndSession();
                }
                else if (type == "SET_VOLUME")
                {
                    lock (_gate)
                    {
                        if (obj?["volume"]?["level"] is JsonValue lv && lv.TryGetValue<double>(out var lvl))
                            _volumeLevel = Math.Clamp(lvl, 0, 1);
                        if (obj?["volume"]?["muted"] is JsonValue mv && mv.TryGetValue<bool>(out var muted))
                            _volumeMuted = muted;
                        BumpStateSeqLocked();
                    }
                    await SendJsonAsync(stream, "receiver-0", msg.SourceId, msg.Namespace, BuildReceiverStatusJson(reqId), ct);
                }
                else if (type == "GET_STATUS")
                {
                    await SendJsonAsync(stream, "receiver-0", msg.SourceId, msg.Namespace, BuildReceiverStatusJson(reqId), ct);
                }
                break;
            }
            case "urn:x-cast:com.google.cast.media":
            {
                JsonObject? obj = null;
                try { obj = JsonNode.Parse(msg.PayloadUtf8) as JsonObject; } catch { }
                var type = (string?)obj?["type"] ?? "";
                int reqId = (int?)obj?["requestId"] ?? 0;

                if (type is "LOAD" or "QUEUE_LOAD")
                {
                    var mediaObj = type == "QUEUE_LOAD"
                        ? (obj?["items"] as JsonArray)?.FirstOrDefault()?["media"] as JsonObject
                        : obj?["media"] as JsonObject;
                    var rawId = ((string?)mediaObj?["contentId"] ?? "").Trim();
                    var rawUrl = ((string?)mediaObj?["contentUrl"] ?? "").Trim();
                    var mediaUrl = rawUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? rawUrl
                        : rawId;
                    var contentType = (string?)mediaObj?["contentType"];
                    if (string.IsNullOrWhiteSpace(contentType))
                        contentType = GuessContentTypeFromUrl(mediaUrl);
                    var title = (string?)mediaObj?["metadata"]?["title"]
                        ?? (string?)mediaObj?["metadata"]?["subtitle"]
                        ?? (Uri.TryCreate(mediaUrl, UriKind.Absolute, out var u) ? Path.GetFileName(u.AbsolutePath) : "");
                    bool autoplay = obj?["autoplay"]?.GetValue<bool>() ?? true;
                    lock (_gate)
                    {
                        _activeMediaUrl = mediaUrl;
                        _activeMediaType = contentType;
                        _activeMediaTitle = string.IsNullOrWhiteSpace(title) ? "Cast Stream" : title;
                        _playerState = autoplay ? "PLAYING" : "PAUSED";
                        _mediaPositionSec = (double?)obj?["currentTime"] ?? 0;
                        _mediaStartedUtc = DateTime.UtcNow;
                        _lastWebFrameBytes = null;
                        if (string.IsNullOrWhiteSpace(_activeSender)) _activeSender = $"Cast ({remoteIp})";
                        _sessionOpen = true;
                        BumpStateSeqLocked();
                    }
                    Log?.Invoke($"CastV2 {type} {contentType} -> {_activeMediaTitle} ({mediaUrl})");
                    SessionOpened?.Invoke(ViewerUrl!, _activeSender, false);
                    SessionUpdated?.Invoke(ViewerUrl!, _activeMediaTitle, false);
                }
                else if (type == "PLAY")
                {
                    lock (_gate)
                    {
                        if (_playerState != "PLAYING")
                        {
                            _mediaStartedUtc = DateTime.UtcNow;
                            _playerState = "PLAYING";
                            BumpStateSeqLocked();
                        }
                    }
                }
                else if (type == "PAUSE")
                {
                    lock (_gate)
                    {
                        if (_playerState == "PLAYING" && _mediaStartedUtc != default)
                            _mediaPositionSec += Math.Max(0, (DateTime.UtcNow - _mediaStartedUtc).TotalSeconds);
                        _playerState = "PAUSED";
                        BumpStateSeqLocked();
                    }
                }
                else if (type == "SEEK")
                {
                    lock (_gate)
                    {
                        _mediaPositionSec = Math.Max(0, (double?)obj?["currentTime"] ?? _mediaPositionSec);
                        _mediaStartedUtc = DateTime.UtcNow;
                        _seekSeq++;
                        BumpStateSeqLocked();
                    }
                }
                else if (type == "STOP")
                {
                    lock (_gate)
                    {
                        ResetMediaStateLocked();
                        BumpStateSeqLocked();
                    }
                }

                await SendJsonAsync(stream, msg.DestinationId, msg.SourceId, msg.Namespace, BuildMediaStatusJson(reqId), ct);
                break;
            }
        }
    }

    JsonObject BuildReceiverStatusJson(int reqId)
    {
        var status = new JsonObject
        {
            ["volume"] = new JsonObject { ["level"] = _volumeLevel, ["muted"] = _volumeMuted },
            ["isActiveInput"] = true,
            ["isStandBy"] = false,
        };
        if (!string.IsNullOrEmpty(_activeSessionId))
        {
            var appId = string.IsNullOrEmpty(_activeAppId) ? "CC1AD845" : _activeAppId;
            status["applications"] = new JsonArray
            {
                new JsonObject
                {
                    ["appId"] = appId,
                    ["universalAppId"] = appId,
                    ["displayName"] = string.IsNullOrWhiteSpace(_activeMediaTitle) ? "AiroNotch Cast" : _activeMediaTitle,
                    ["iconUrl"] = "",
                    ["isIdleScreen"] = false,
                    ["launchedFromCloud"] = false,
                    ["sessionId"] = _activeSessionId,
                    ["statusText"] = string.IsNullOrWhiteSpace(_activeMediaTitle) ? "Ready To Cast" : _activeMediaTitle,
                    ["transportId"] = "transport-cast-1",
                    ["namespaces"] = new JsonArray
                    {
                        new JsonObject { ["name"] = "urn:x-cast:com.google.cast.media" },
                    },
                },
            };
        }
        return new JsonObject
        {
            ["requestId"] = reqId,
            ["type"] = "RECEIVER_STATUS",
            ["status"] = status,
        };
    }

    JsonObject BuildMediaStatusJson(int reqId)
    {
        lock (_gate)
        {
            if (_playerState == "IDLE" || string.IsNullOrEmpty(_activeMediaUrl))
            {
                return new JsonObject
                {
                    ["requestId"] = reqId,
                    ["type"] = "MEDIA_STATUS",
                    ["status"] = new JsonArray(),
                };
            }
            double current = _mediaPositionSec;
            if (_playerState == "PLAYING" && _mediaStartedUtc != default)
                current += Math.Max(0, (DateTime.UtcNow - _mediaStartedUtc).TotalSeconds);

            return new JsonObject
            {
                ["requestId"] = reqId,
                ["type"] = "MEDIA_STATUS",
                ["status"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["mediaSessionId"] = 1,
                        ["playbackRate"] = 1,
                        ["playerState"] = _playerState,
                        ["currentTime"] = Math.Round(current, 2),
                        ["supportedMediaCommands"] = 15,
                        ["volume"] = new JsonObject { ["level"] = _volumeLevel, ["muted"] = _volumeMuted },
                        ["media"] = new JsonObject
                        {
                            ["contentId"] = _activeMediaUrl,
                            ["contentType"] = _activeMediaType,
                            ["streamType"] = "BUFFERED",
                            ["metadata"] = new JsonObject { ["title"] = _activeMediaTitle },
                        },
                    },
                },
            };
        }
    }

    static Task SendJsonAsync(Stream s, string src, string dst, string ns, JsonObject obj, CancellationToken ct) =>
        WriteCastFrameAsync(s, new CastProtoMsg
        {
            SourceId = src,
            DestinationId = dst,
            Namespace = ns,
            PayloadUtf8 = obj.ToJsonString(),
        }, ct);

    // ------------------------------------------------------------------ CastV2 Protobuf Wire Codec

    public sealed class CastProtoMsg
    {
        public string SourceId { get; set; } = "receiver-0";
        public string DestinationId { get; set; } = "sender-0";
        public string Namespace { get; set; } = "";
        public bool IsBinary { get; set; }
        public string PayloadUtf8 { get; set; } = "";
        public byte[]? PayloadBinary { get; set; }
    }

    public static async Task WriteCastFrameAsync(Stream stream, CastProtoMsg msg, CancellationToken ct)
    {
        var encoded = EncodeCastProto(msg);
        var hdr = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(hdr, (uint)encoded.Length);
        await stream.WriteAsync(hdr, ct);
        await stream.WriteAsync(encoded, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task<CastProtoMsg?> ReadCastFrameAsync(Stream stream, CancellationToken ct)
    {
        var hdr = new byte[4];
        if (!await ReadExactAsync(stream, hdr, ct)) return null;
        int len = (int)BinaryPrimitives.ReadUInt32BigEndian(hdr);
        if (len <= 0 || len > 4 * 1024 * 1024) return null;
        var buf = new byte[len];
        if (!await ReadExactAsync(stream, buf, ct)) return null;
        return DecodeCastProto(buf);
    }

    static async Task<bool> ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(read, buf.Length - read), ct);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    public static byte[] EncodeCastProto(CastProtoMsg m)
    {
        using var ms = new MemoryStream();
        WriteVarintField(ms, 1, 0); // CASTV2_1_0
        WriteStringField(ms, 2, m.SourceId);
        WriteStringField(ms, 3, m.DestinationId);
        WriteStringField(ms, 4, m.Namespace);
        WriteVarintField(ms, 5, m.IsBinary ? 1UL : 0UL);
        if (m.IsBinary && m.PayloadBinary is not null)
            WriteBytesField(ms, 7, m.PayloadBinary);
        else if (!string.IsNullOrEmpty(m.PayloadUtf8))
            WriteStringField(ms, 6, m.PayloadUtf8);
        return ms.ToArray();
    }

    public static CastProtoMsg DecodeCastProto(byte[] data)
    {
        var m = new CastProtoMsg();
        int pos = 0;
        while (pos < data.Length)
        {
            ulong tag = ReadVarint(data, ref pos);
            int field = (int)(tag >> 3);
            int wire = (int)(tag & 7);
            if (wire == 0)
            {
                ulong val = ReadVarint(data, ref pos);
                if (field == 5) m.IsBinary = val == 1;
            }
            else if (wire == 2)
            {
                int len = (int)ReadVarint(data, ref pos);
                if (len < 0 || pos + len > data.Length) break;
                var slice = data.AsSpan(pos, len);
                pos += len;
                switch (field)
                {
                    case 2: m.SourceId = Encoding.UTF8.GetString(slice); break;
                    case 3: m.DestinationId = Encoding.UTF8.GetString(slice); break;
                    case 4: m.Namespace = Encoding.UTF8.GetString(slice); break;
                    case 6: m.PayloadUtf8 = Encoding.UTF8.GetString(slice); break;
                    case 7: m.PayloadBinary = slice.ToArray(); break;
                }
            }
            else break;
        }
        return m;
    }

    internal static byte[] BuildDeviceAuthResponse(X509Certificate2 cert, RSA rsa, byte[] challengePayload)
    {
        // Inner AuthResponse { signature(1), client_auth_certificate(2), hash_algorithm(6)=SHA256(1) } -> wrapped in DeviceAuthMessage.response(2)
        var certDer = cert.Export(X509ContentType.Cert);
        var sig = rsa.SignData(challengePayload.Length > 0 ? challengePayload : [0], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var inner = new MemoryStream();
        WriteBytesField(inner, 1, sig);
        WriteBytesField(inner, 2, certDer);
        WriteVarintField(inner, 6, 1); // HashAlgorithm.SHA256 = 1 (field 6 in cast_channel.proto AuthResponse)
        using var outer = new MemoryStream();
        WriteBytesField(outer, 2, inner.ToArray());
        return outer.ToArray();
    }

    static void WriteVarintField(Stream s, int field, ulong val)
    {
        WriteRawVarint(s, (ulong)((field << 3) | 0));
        WriteRawVarint(s, val);
    }

    static void WriteStringField(Stream s, int field, string value) =>
        WriteBytesField(s, field, Encoding.UTF8.GetBytes(value));

    static void WriteBytesField(Stream s, int field, byte[] data)
    {
        WriteRawVarint(s, (ulong)((field << 3) | 2));
        WriteRawVarint(s, (ulong)data.Length);
        s.Write(data, 0, data.Length);
    }

    static void WriteRawVarint(Stream s, ulong v)
    {
        while (v >= 0x80)
        {
            s.WriteByte((byte)((v & 0x7F) | 0x80));
            v >>= 7;
        }
        s.WriteByte((byte)v);
    }

    static ulong ReadVarint(byte[] b, ref int pos)
    {
        ulong result = 0;
        int shift = 0;
        while (pos < b.Length)
        {
            byte cur = b[pos++];
            result |= (ulong)(cur & 0x7F) << shift;
            if ((cur & 0x80) == 0) break;
            shift += 7;
        }
        return result;
    }

    // ------------------------------------------------------------------ HTTP / HTTPS Player, DIAL & Android Companion Portal

    async Task AcceptHttpLoop(TcpListener listener, bool isTls, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleHttpClientAsync(client, isTls, ct), ct);
        }
    }

    async Task HandleHttpClientAsync(TcpClient client, bool isTls, CancellationToken ct)
    {
        try
        {
            using var owned = client;
            var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "Android";
            using var net = client.GetStream();
            Stream stream = net;
            SslStream? ssl = null;
            if (isTls && _cert is not null)
            {
                ssl = new SslStream(net, false);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _cert,
                    ClientCertificateRequired = false,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                }, ct);
                stream = ssl;
            }
            try
            {
                await HandleHttpStreamAsync(stream, isTls, remoteIp, ct);
            }
            finally
            {
                if (ssl is not null) await ssl.DisposeAsync();
            }
        }
        catch { }
    }

    async Task HandleHttpStreamAsync(Stream stream, bool isTls, string remoteIp, CancellationToken ct)
    {
        var req = await ReadHttpRequestAsync(stream, ct);
        if (req is null) return;

        var (method, target, contentTypeHdr, rangeHeader, headers, body, tempUploadPath, tempUploadLen) = req.Value;
        var path = target.Split('?')[0];

        if (method == "OPTIONS")
        {
            await WriteHttpResponseAsync(stream, 200, "text/plain", "", ct);
            return;
        }

        if (method is "SUBSCRIBE" or "UNSUBSCRIBE" && path.StartsWith("/dlna/event/", StringComparison.OrdinalIgnoreCase))
        {
            var sid = headers.TryGetValue("SID", out var existingSid) && !string.IsNullOrWhiteSpace(existingSid)
                ? existingSid.Trim()
                : $"uuid:{Guid.NewGuid():D}";
            var subHdr = method == "SUBSCRIBE"
                ? Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nSID: {sid}\r\nTIMEOUT: Second-1800\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")
                : Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(subHdr, ct);
            await stream.FlushAsync(ct);
            return;
        }

        if (method == "GET" && path == "/dlna/device.xml")
        {
            var xml = DlnaRendererProtocol.BuildDeviceDescriptionXml(_deviceName, _dlnaUuid, $"http://{_lanIp}:{_httpPort}");
            await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", xml, ct);
            return;
        }

        if (method == "GET" && path == "/dlna/avtransport.xml")
        {
            await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", DlnaRendererProtocol.AvTransportScpdXml, ct);
            return;
        }

        if (method == "GET" && path == "/dlna/renderingcontrol.xml")
        {
            await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", DlnaRendererProtocol.RenderingControlScpdXml, ct);
            return;
        }

        if (method == "GET" && path == "/dlna/connectionmanager.xml")
        {
            await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", DlnaRendererProtocol.ConnectionManagerScpdXml, ct);
            return;
        }

        if (method == "POST" && path.StartsWith("/dlna/control/", StringComparison.OrdinalIgnoreCase))
        {
            await HandleDlnaControlAsync(stream, path, headers, body, remoteIp, ct);
            return;
        }

        if (method == "GET" && path == "/setup/icon.png")
        {
            var hdr = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {IconPng.Length}\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(hdr, ct);
            await stream.WriteAsync(IconPng, ct);
            await stream.FlushAsync(ct);
            return;
        }

        if (method == "GET" && path == "/setup/eureka_info")
        {
            var info = new JsonObject
            {
                ["name"] = _deviceName,
                ["cast_build_revision"] = "1.56.281627",
                ["version"] = 12,
                ["ip_address"] = _lanIp,
                ["has_update"] = false,
                ["uptime"] = Environment.TickCount64 / 1000.0,
                ["net"] = new JsonObject { ["ip_address"] = _lanIp },
                ["device_info"] = new JsonObject
                {
                    ["manufacturer"] = "AiroNotch",
                    ["model_name"] = "AiroNotch Cast",
                    ["ssdp_udn"] = _deviceId,
                },
            };
            await WriteHttpResponseAsync(stream, 200, "application/json", info.ToJsonString(), ct);
            return;
        }

        if (method == "GET" && path == "/ssdp/device-desc.xml")
        {
            var xml = $"""
<?xml version="1.0"?>
<root xmlns="urn:schemas-upnp-org:device-1-0">
  <specVersion><major>1</major><minor>0</minor></specVersion>
  <device>
    <deviceType>urn:dial-multiscreen-org:device:dial:1</deviceType>
    <friendlyName>{WebUtility.HtmlEncode(_deviceName)}</friendlyName>
    <manufacturer>AiroNotch</manufacturer>
    <modelName>AiroNotch Cast</modelName>
    <UDN>uuid:{_deviceId}</UDN>
  </device>
</root>
""";
            var payload = Encoding.UTF8.GetBytes(xml);
            var hdr = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: application/xml\r\nApplication-URL: http://{_lanIp}:{_httpPort}/apps/\r\nContent-Length: {payload.Length}\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(hdr, ct);
            await stream.WriteAsync(payload, ct);
            await stream.FlushAsync(ct);
            return;
        }

        if (path.StartsWith("/apps/", StringComparison.OrdinalIgnoreCase))
        {
            var appName = path["/apps/".Length..];
            var dialXml = $"""
<?xml version="1.0" encoding="UTF-8"?>
<service xmlns="urn:dial-multiscreen-org:schemas:dial" dialVer="2.1">
  <name>{WebUtility.HtmlEncode(appName)}</name>
  <options allowStop="true"/>
  <state>stopped</state>
</service>
""";
            await WriteHttpResponseAsync(stream, 200, "application/xml", dialXml, ct);
            return;
        }

        if (method == "GET" && path == "/cast/state")
        {
            var qs = ParseQuery(target);
            TaskCompletionSource<long>? waitTcs = null;
            if (qs.TryGetValue("waitSeq", out var ws) && long.TryParse(ws, out var afterSeq))
            {
                lock (_gate)
                {
                    if (_stateSeq == afterSeq && _stateWaiters.Count < 16)
                    {
                        waitTcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _stateWaiters.Add(waitTcs);
                    }
                }
            }
            if (waitTcs is not null)
            {
                try { await Task.WhenAny(waitTcs.Task, Task.Delay(25000, ct)); }
                finally { lock (_gate) _stateWaiters.Remove(waitTcs); }
            }
            string json;
            lock (_gate)
            {
                double current = _mediaPositionSec;
                if (_playerState == "PLAYING" && _mediaStartedUtc != default)
                    current += Math.Max(0, (DateTime.UtcNow - _mediaStartedUtc).TotalSeconds);
                json = JsonSerializer.Serialize(new
                {
                    seq = _stateSeq,
                    seekSeq = _seekSeq,
                    sender = _activeSender,
                    title = _activeMediaTitle,
                    url = _activeMediaUrl,
                    contentType = _activeMediaType,
                    playerState = _playerState,
                    position = Math.Round(current, 2),
                    duration = Math.Round(_mediaDurationSec, 2),
                    muted = _volumeMuted,
                    volume = _volumeLevel,
                    hasFrame = _lastWebFrameBytes is { Length: > 0 },
                });
            }
            await WriteHttpResponseAsync(stream, 200, "application/json", json, ct);
            return;
        }

        if (method == "POST" && path == "/cast/telemetry")
        {
            try
            {
                var obj = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject;
                double pos = (double?)obj?["position"] ?? -1;
                double dur = (double?)obj?["duration"] ?? -1;
                lock (_gate)
                {
                    if (dur > 0 && !double.IsNaN(dur) && !double.IsInfinity(dur))
                        _mediaDurationSec = dur;
                    if (pos >= 0 && !double.IsNaN(pos) && !double.IsInfinity(pos))
                    {
                        _mediaPositionSec = pos;
                        if (_playerState == "PLAYING") _mediaStartedUtc = DateTime.UtcNow;
                    }
                }
            }
            catch { }
            await WriteHttpResponseAsync(stream, 200, "application/json", """{"ok":true}""", ct);
            return;
        }

        if (method == "GET" && path == "/cast/frame/latest")
        {
            byte[]? frameBytes;
            string frameType;
            lock (_gate)
            {
                frameBytes = _lastWebFrameBytes;
                frameType = _lastWebFrameType;
            }
            if (frameBytes is null || frameBytes.Length == 0)
            {
                await WriteHttpResponseAsync(stream, 404, "text/plain", "No frame", ct);
                return;
            }
            var hdr = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: {frameType}\r\nContent-Length: {frameBytes.Length}\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(hdr, ct);
            await stream.WriteAsync(frameBytes, ct);
            await stream.FlushAsync(ct);
            return;
        }

        if (method == "POST" && path == "/cast/frame")
        {
            byte[]? rawFrame = null;
            string frameType = "image/jpeg";
            if (contentTypeHdr.Contains("image/", StringComparison.OrdinalIgnoreCase) && body.Length > 0)
            {
                rawFrame = body;
                frameType = contentTypeHdr.Split(';')[0].Trim();
            }
            else
            {
                var frameStr = Encoding.UTF8.GetString(body).Trim();
                int comma = frameStr.IndexOf(',');
                if (frameStr.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 5)
                {
                    var meta = frameStr[5..comma];
                    var mimeEnd = meta.IndexOf(';');
                    if (mimeEnd > 0) frameType = meta[..mimeEnd];
                    try { rawFrame = Convert.FromBase64String(frameStr[(comma + 1)..]); } catch { }
                }
            }
            if (rawFrame is null || rawFrame.Length == 0)
            {
                await WriteHttpResponseAsync(stream, 400, "application/json", """{"ok":false}""", ct);
                return;
            }
            bool firstOpen;
            lock (_gate)
            {
                firstOpen = string.IsNullOrEmpty(_activeSender);
                if (firstOpen) _activeSender = "Android Mirror";
                _lastWebFrameBytes = rawFrame;
                _lastWebFrameType = frameType;
                _playerState = "PLAYING";
                _sessionOpen = true;
                BumpStateSeqLocked();
            }
            if (firstOpen)
                SessionOpened?.Invoke(ViewerUrl!, _activeSender, true);
            await WriteHttpResponseAsync(stream, 200, "application/json", """{"ok":true}""", ct);
            return;
        }

        if (method == "POST" && path == "/cast/upload")
        {
            var qs = ParseQuery(target);
            var fileName = qs.GetValueOrDefault("name", "Cast Media");
            var contentType = qs.GetValueOrDefault("type", "video/mp4");
            bool fireOpen;
            lock (_gate)
            {
                fireOpen = !_sessionOpen;
                _sessionOpen = true;
                ResetMediaStateLocked();
                _uploadedMediaPath = tempUploadPath;
                _uploadedMediaBytes = tempUploadPath is null ? body : null;
                _uploadedMediaLength = tempUploadPath is not null ? tempUploadLen : body.Length;
                _uploadedMediaType = string.IsNullOrWhiteSpace(contentType) ? "video/mp4" : contentType;
                _activeMediaUrl = $"/cast/media/current?seq={_stateSeq + 1}";
                _activeMediaTitle = string.IsNullOrWhiteSpace(fileName) ? "Cast Media" : fileName;
                _activeMediaType = _uploadedMediaType;
                _playerState = "PLAYING";
                _mediaStartedUtc = DateTime.UtcNow;
                if (string.IsNullOrWhiteSpace(_activeSender)) _activeSender = "Android Cast";
                BumpStateSeqLocked();
            }
            if (fireOpen) SessionOpened?.Invoke(ViewerUrl!, _activeSender, false);
            SessionUpdated?.Invoke(ViewerUrl!, _activeMediaTitle, false);
            await WriteHttpResponseAsync(stream, 200, "application/json", """{"ok":true}""", ct);
            return;
        }

        if (method == "POST" && path == "/cast/url")
        {
            string mediaUrl = "";
            try
            {
                var obj = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject;
                mediaUrl = ((string?)obj?["url"] ?? "").Trim();
            }
            catch { }
            if (string.IsNullOrWhiteSpace(mediaUrl))
            {
                await WriteHttpResponseAsync(stream, 400, "application/json", """{"ok":false}""", ct);
                return;
            }
            bool fireOpen;
            lock (_gate)
            {
                fireOpen = !_sessionOpen;
                _sessionOpen = true;
                ResetMediaStateLocked();
                _activeMediaUrl = mediaUrl;
                _activeMediaTitle = "Cast Stream";
                _activeMediaType = GuessContentTypeFromUrl(mediaUrl);
                _playerState = "PLAYING";
                _mediaStartedUtc = DateTime.UtcNow;
                if (string.IsNullOrWhiteSpace(_activeSender)) _activeSender = "Android Cast";
                BumpStateSeqLocked();
            }
            if (fireOpen) SessionOpened?.Invoke(ViewerUrl!, _activeSender, false);
            SessionUpdated?.Invoke(ViewerUrl!, _activeMediaTitle, false);
            await WriteHttpResponseAsync(stream, 200, "application/json", """{"ok":true}""", ct);
            return;
        }

        if (method is "GET" or "HEAD" && path == "/cast/media/current")
        {
            byte[]? memBytes;
            string? filePath;
            long totalLen;
            string ctype;
            lock (_gate)
            {
                memBytes = _uploadedMediaBytes;
                filePath = _uploadedMediaPath;
                totalLen = _uploadedMediaLength;
                ctype = _uploadedMediaType;
            }
            if ((memBytes is null || memBytes.Length == 0) && (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)))
            {
                await WriteHttpResponseAsync(stream, 404, "text/plain", "No media", ct);
                return;
            }
            if (totalLen <= 0 && memBytes is not null) totalLen = memBytes.Length;

            long start = 0;
            long end = totalLen - 1;
            bool isPartial = TryParseByteRange(rangeHeader, totalLen, out start, out end);
            long sendLen = Math.Max(0, end - start + 1);
            var statusLine = isPartial ? "HTTP/1.1 206 Partial Content" : "HTTP/1.1 200 OK";
            var extraRange = isPartial ? $"Content-Range: bytes {start}-{end}/{totalLen}\r\n" : "";
            var hdr = Encoding.ASCII.GetBytes(
                $"{statusLine}\r\nContent-Type: {ctype}\r\nContent-Length: {sendLen}\r\n{extraRange}Accept-Ranges: bytes\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(hdr, ct);
            if (method != "HEAD" && sendLen > 0)
            {
                if (memBytes is not null)
                {
                    await stream.WriteAsync(memBytes.AsMemory((int)start, (int)sendLen), ct);
                }
                else if (filePath is not null)
                {
                    await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
                    fs.Seek(start, SeekOrigin.Begin);
                    var copyBuf = new byte[65536];
                    long remaining = sendLen;
                    while (remaining > 0)
                    {
                        int n = await fs.ReadAsync(copyBuf.AsMemory(0, (int)Math.Min(copyBuf.Length, remaining)), ct);
                        if (n <= 0) break;
                        await stream.WriteAsync(copyBuf.AsMemory(0, n), ct);
                        remaining -= n;
                    }
                }
            }
            await stream.FlushAsync(ct);
            return;
        }

        if (method == "POST" && path == "/cast/stop")
        {
            EndSession();
            await WriteHttpResponseAsync(stream, 200, "application/json", """{"ok":true}""", ct);
            return;
        }

        if (method == "GET" && path == "/cast")
        {
            bool senderMode = target.Contains("sender=1", StringComparison.OrdinalIgnoreCase);
            await WriteHttpResponseAsync(stream, 200, "text/html; charset=utf-8",
                senderMode ? BuildAndroidSenderHtml(isTls) : BuildViewerHtml(), ct);
            return;
        }

        await WriteHttpResponseAsync(stream, 404, "text/plain", "Not found", ct);
    }

    static bool TryParseByteRange(string rangeHeader, long totalLen, out long start, out long end)
    {
        start = 0;
        end = totalLen - 1;
        if (string.IsNullOrWhiteSpace(rangeHeader) || totalLen <= 0) return false;
        if (!rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
        var spec = rangeHeader["bytes=".Length..].Split(',')[0].Trim();
        int dash = spec.IndexOf('-');
        if (dash < 0) return false;
        var sPart = spec[..dash].Trim();
        var ePart = spec[(dash + 1)..].Trim();
        if (sPart.Length == 0 && long.TryParse(ePart, out long suffixLen) && suffixLen > 0)
        {
            start = Math.Max(0, totalLen - suffixLen);
            end = totalLen - 1;
            return true;
        }
        if (!long.TryParse(sPart, out start) || start < 0 || start >= totalLen) return false;
        if (ePart.Length == 0 || !long.TryParse(ePart, out end) || end >= totalLen)
            end = totalLen - 1;
        return end >= start;
    }

    static int FindHeaderEnd(MemoryStream ms) =>
        ms.GetBuffer().AsSpan(0, (int)ms.Length).IndexOf("\r\n\r\n"u8);

    static async Task<(string Method, string Target, string ContentType, string RangeHeader, Dictionary<string, string> Headers, byte[] Body, string? TempFile, long TempLen)?>
        ReadHttpRequestAsync(Stream stream, CancellationToken ct)
    {
        var buf = new byte[16384];
        using var ms = new MemoryStream();
        int hdrEnd = -1;
        while (ms.Length < 64 * 1024)
        {
            int n = await stream.ReadAsync(buf, ct);
            if (n <= 0) return null;
            ms.Write(buf, 0, n);
            hdrEnd = FindHeaderEnd(ms);
            if (hdrEnd >= 0) break;
        }
        if (hdrEnd < 0) return null;

        var all = ms.ToArray();
        var head = Encoding.ASCII.GetString(all, 0, hdrEnd);
        var lines = head.Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        long contentLen = 0;
        string contentType = "";
        string rangeHdr = "";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int c = line.IndexOf(':');
            if (c <= 0) continue;
            var k = line[..c].Trim();
            var v = line[(c + 1)..].Trim();
            headers[k] = v;
            if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                long.TryParse(v, out contentLen);
            else if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                contentType = v;
            else if (k.Equals("Range", StringComparison.OrdinalIgnoreCase))
                rangeHdr = v;
        }

        var method = first[0];
        var target = first[1];
        int bodyStart = hdrEnd + 4;
        int initialLen = Math.Max(0, all.Length - bodyStart);

        if (headers.TryGetValue("Expect", out var expectHdr) &&
            expectHdr.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), ct);
        }

        // Stream large media uploads to disk rather than exhausting RAM or truncating at 150 MB.
        bool streamToDisk = method == "POST" && target.StartsWith("/cast/upload", StringComparison.OrdinalIgnoreCase) && contentLen > 4 * 1024 * 1024;
        if (streamToDisk)
        {
            long targetLen = Math.Min(contentLen, 2L * 1024 * 1024 * 1024);
            var dir = Path.Combine(AppLogger.DataDir, "cast-media");
            Directory.CreateDirectory(dir);
            var tmpPath = Path.Combine(dir, $"upload-{Guid.NewGuid():N}.bin");
            long written = 0;
            await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.Read, 65536, useAsync: true))
            {
                if (initialLen > 0)
                {
                    int take = (int)Math.Min(initialLen, targetLen);
                    await fs.WriteAsync(all.AsMemory(bodyStart, take), ct);
                    written += take;
                }
                while (written < targetLen)
                {
                    int n = await stream.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, targetLen - written)), ct);
                    if (n <= 0) break;
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    written += n;
                }
            }
            return (method, target, contentType, rangeHdr, headers, [], tmpPath, written);
        }

        if (contentLen <= 0 &&
            headers.TryGetValue("Transfer-Encoding", out var teHdr) &&
            teHdr.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            var chunkedBytes = await ReadChunkedBodyAsync(stream, all, bodyStart, initialLen, ct);
            return (method, target, contentType, rangeHdr, headers, chunkedBytes, null, 0);
        }

        var bodyMs = new MemoryStream();
        if (initialLen > 0) bodyMs.Write(all, bodyStart, initialLen);
        long memLimit = Math.Min(contentLen, 64 * 1024 * 1024);
        while (bodyMs.Length < memLimit)
        {
            int n = await stream.ReadAsync(buf, ct);
            if (n <= 0) break;
            bodyMs.Write(buf, 0, n);
        }
        return (method, target, contentType, rangeHdr, headers, bodyMs.ToArray(), null, 0);
    }

    static async Task<byte[]> ReadChunkedBodyAsync(Stream stream, byte[] initialBuf, int offset, int count, CancellationToken ct)
    {
        var raw = new MemoryStream();
        if (count > 0) raw.Write(initialBuf, offset, count);
        var decoded = new MemoryStream();
        var tmp = new byte[16384];
        int parsePos = 0;

        while (decoded.Length < 64 * 1024 * 1024)
        {
            var data = raw.GetBuffer();
            int avail = (int)raw.Length;
            int rel = data.AsSpan(parsePos, avail - parsePos).IndexOf("\r\n"u8);
            int crlf = rel >= 0 ? parsePos + rel : -1;
            if (crlf >= 0)
            {
                var sizeHex = Encoding.ASCII.GetString(data, parsePos, crlf - parsePos).Split(';')[0].Trim();
                if (!int.TryParse(sizeHex, System.Globalization.NumberStyles.HexNumber, null, out int chunkSize) || chunkSize < 0)
                    break;
                int dataStart = crlf + 2;
                if (chunkSize == 0)
                    break;
                while ((int)raw.Length < dataStart + chunkSize + 2)
                {
                    int n = await stream.ReadAsync(tmp, ct);
                    if (n <= 0) return decoded.ToArray();
                    raw.Position = raw.Length;
                    raw.Write(tmp, 0, n);
                }
                decoded.Write(raw.GetBuffer(), dataStart, chunkSize);
                parsePos = dataStart + chunkSize + 2;
                continue;
            }
            int readN = await stream.ReadAsync(tmp, ct);
            if (readN <= 0) break;
            raw.Position = raw.Length;
            raw.Write(tmp, 0, readN);
        }
        return decoded.ToArray();
    }

    static async Task WriteHttpResponseAsync(Stream s, int code, string contentType, string body, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var hdr = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code} OK\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\nAccess-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\nAccess-Control-Allow-Headers: Content-Type\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(hdr, ct);
        await s.WriteAsync(payload, ct);
        await s.FlushAsync(ct);
    }

    string BuildViewerHtml() => $$"""
<!doctype html>
<html>
<head>
<meta charset="utf-8"><title>{{WebUtility.HtmlEncode(_deviceName)}} · Cast</title>
<style>
  html,body{margin:0;height:100%;background:#000;color:#fff;font-family:Segoe UI,sans-serif;overflow:hidden;display:flex;align-items:center;justify-content:center}
  video,img#frame{width:100%;height:100%;object-fit:contain;display:none}
  #idle,#audioCard{text-align:center;max-width:460px;padding:24px}
  #audioCard{display:none}
  .pill{display:inline-block;padding:6px 14px;border-radius:99px;background:rgba(48,209,88,0.16);color:#30D158;font-size:12px;font-weight:600;margin-bottom:12px}
  h2{margin:0 0 8px;font-size:20px} p{color:#9ca3af;font-size:13px;line-height:1.5}
  code{background:rgba(255,255,255,0.1);padding:4px 8px;border-radius:6px;font-size:12px;color:#e5e7eb}
  #err{position:fixed;bottom:14px;left:50%;transform:translateX(-50%);background:rgba(239,68,68,0.92);color:#fff;padding:8px 14px;border-radius:10px;font-size:12px;display:none}
</style>
</head>
<body>
  <div id="idle">
    <div class="pill">Cast &amp; DLNA Receiver Active</div>
    <h2>{{WebUtility.HtmlEncode(_deviceName)}}</h2>
    <p>Cast videos, photos &amp; music from Android DLNA, VLC, BubbleUPnP, or browser.<br><br>Companion Portal (files, URLs &amp; mirror):<br><code>http://{{_lanIp}}:{{_httpPort}}/cast?sender=1</code></p>
  </div>
  <div id="audioCard">
    <div class="pill">Playing Audio Cast</div>
    <h2 id="audioTitle">Audio Stream</h2>
    <p id="audioSender">Connected</p>
  </div>
  <video id="vid" controls autoplay playsinline></video>
  <img id="frame" />
  <div id="err"></div>
<script>
  let lastSeq = -1, lastSeekSeq = -1, lastUrl = "", pendingImgUrl = "", lastContentType = "", loadingFrame = false, activeFrameMode = false, lastTelMs = 0, hideIdleTimer = null;
  const vid = document.getElementById('vid'), fr = document.getElementById('frame'), idle = document.getElementById('idle'), err = document.getElementById('err');
  const audioCard = document.getElementById('audioCard'), audioTitle = document.getElementById('audioTitle'), audioSender = document.getElementById('audioSender');
  function clearIdleTimer(){ if(hideIdleTimer){ clearTimeout(hideIdleTimer); hideIdleTimer = null; } }
  vid.onerror = () => {
    if (!lastUrl) return;
    if (!lastContentType.startsWith('video/') && !lastContentType.startsWith('audio/')) {
      fr.onload = () => { err.style.display='none'; vid.style.display='none'; audioCard.style.display='none'; fr.style.display='block'; };
      fr.onerror = () => { err.innerText = 'Unable to play stream format natively in viewer: ' + lastUrl; err.style.display = 'block'; };
      fr.src = lastUrl;
      return;
    }
    err.innerText = 'Unable to play stream format natively in viewer: ' + lastUrl;
    err.style.display = 'block';
  };
  function postTelemetry(){
    if (!lastUrl || vid.style.display === 'none') return;
    const now = Date.now();
    if (now - lastTelMs < 1200) return;
    lastTelMs = now;
    const pos = isFinite(vid.currentTime) ? vid.currentTime : 0;
    const dur = isFinite(vid.duration) ? vid.duration : 0;
    fetch('/cast/telemetry', {method:'POST', headers:{'Content-Type':'application/json'}, body: JSON.stringify({position: pos, duration: dur})}).catch(()=>{});
  }
  vid.onloadedmetadata = postTelemetry;
  vid.ontimeupdate = postTelemetry;
  function loadLatestFrame(seq){
    if(loadingFrame) return;
    loadingFrame = true;
    const pre = new Image();
    pre.onload = () => { fr.src = pre.src; loadingFrame = false; };
    pre.onerror = () => { loadingFrame = false; };
    pre.src = '/cast/frame/latest?seq=' + seq;
  }
  async function tick(){
    let nextWaitMs = 0;
    try{
      const url = lastSeq >= 0 && !activeFrameMode ? ('/cast/state?waitSeq=' + lastSeq) : '/cast/state';
      const r = await fetch(url);
      const s = await r.json();
      activeFrameMode = !!s.hasFrame;
      if(s.seq !== lastSeq){
        lastSeq = s.seq;
        lastContentType = (s.contentType || '').toLowerCase();
        err.style.display = 'none';
        if(s.hasFrame){
          clearIdleTimer();
          idle.style.display='none'; audioCard.style.display='none'; vid.pause(); vid.style.display='none';
          fr.style.display='block';
          loadLatestFrame(s.seq);
        } else if(s.url && lastContentType.startsWith('image/')){
          clearIdleTimer();
          idle.style.display='none'; audioCard.style.display='none'; vid.pause(); vid.style.display='none';
          pendingImgUrl = s.url;
          lastUrl = s.url;
          if (fr.style.display === 'block' && fr.src) {
            const pre = new Image();
            pre.onload = () => { if (pendingImgUrl === s.url) { fr.src = s.url; fr.style.display='block'; } };
            pre.onerror = () => { if (pendingImgUrl === s.url) { fr.src = s.url; fr.style.display='block'; } };
            pre.src = s.url;
          } else {
            fr.style.display='block';
            fr.src = s.url;
          }
        } else if(s.url){
          clearIdleTimer();
          pendingImgUrl = '';
          idle.style.display='none'; fr.style.display='none';
          if (lastContentType.startsWith('audio/')) {
            audioTitle.innerText = s.title || 'Audio Stream';
            audioSender.innerText = s.sender || 'DLNA Audio';
            audioCard.style.display = 'block';
          } else {
            audioCard.style.display = 'none';
          }
          vid.style.display='block';
          if(lastUrl !== s.url){ lastUrl = s.url; vid.src = s.url; }
          if(typeof s.seekSeq === 'number' && s.seekSeq !== lastSeekSeq){
            lastSeekSeq = s.seekSeq;
            if (typeof s.position === 'number' && isFinite(s.position)) { try { vid.currentTime = s.position; } catch {} }
          }
          vid.muted = !!s.muted;
          if(typeof s.volume === 'number') vid.volume = Math.max(0, Math.min(1, s.volume));
          if(s.playerState === 'PAUSED' || s.playerState === 'STOPPED') vid.pause(); else vid.play().catch(()=>{});
        } else {
          pendingImgUrl = '';
          vid.pause(); vid.style.display='none'; audioCard.style.display='none'; lastUrl='';
          if (fr.style.display === 'block') {
            clearIdleTimer();
            hideIdleTimer = setTimeout(() => { fr.style.display='none'; idle.style.display='block'; }, 1200);
          } else {
            fr.style.display='none'; idle.style.display='block';
          }
        }
      }
      if (activeFrameMode) nextWaitMs = 50;
    }catch{ nextWaitMs = 250; }
    setTimeout(tick, nextWaitMs);
  }
  tick();
</script>
</body>
</html>
""";

    string BuildAndroidSenderHtml(bool isTls) => $$"""
<!doctype html>
<html>
<head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Cast to {{WebUtility.HtmlEncode(_deviceName)}}</title>
<style>
  body{margin:0;padding:20px;background:#090d16;color:#f8fafc;font-family:system-ui,sans-serif;text-align:center}
  .card{max-width:440px;margin:auto;background:#111827;border:1px solid #1f2937;border-radius:18px;padding:22px}
  button,.btn{background:#30D158;color:#052e16;border:0;border-radius:12px;padding:12px 18px;font-weight:700;font-size:15px;width:100%;margin-top:12px;cursor:pointer;display:block;text-decoration:none;box-sizing:border-box}
  button.sec{background:#2563eb;color:#fff}
  button.stop{background:#ef4444;color:#fff}
  .httpsBanner{background:rgba(37,99,235,0.16);border:1px solid rgba(59,130,246,0.45);border-radius:12px;padding:10px 12px;margin-top:12px;font-size:13px;color:#dbeafe}
</style>
</head>
<body>
  <div class="card">
    <h2>Cast to {{WebUtility.HtmlEncode(_deviceName)}}</h2>
    <p id="status" style="color:#9ca3af">Ready on LAN. Cast a video, photo, stream URL, or live mirror.</p>
    <input id="filePick" type="file" accept="video/*,image/*,audio/*" style="display:none" onchange="castFile(this.files[0])" />
    <button onclick="document.getElementById('filePick').click()">Cast Video / Photo / Audio</button>
    <div style="display:flex;gap:8px;margin-top:10px">
      <input id="urlIn" placeholder="Paste video/image URL..." style="flex:1;padding:10px 12px;border-radius:10px;border:1px solid #374151;background:#0b1220;color:#fff;font-size:13px" />
      <button onclick="castUrl()" style="width:auto;margin:0;padding:10px 14px">Cast</button>
    </div>
    <div id="httpsHint" class="httpsBanner" style="display:none">
      Android requires HTTPS for live camera mirror (tap Advanced &rarr; Proceed once).
      <a class="btn" style="background:#1d4ed8;color:#fff;margin-top:8px" href="https://{{_lanIp}}:{{_httpsPort}}/cast?sender=1">Open Secure HTTPS Mirror Portal</a>
    </div>
    <button id="mirrorBtn" class="sec" onclick="startCast()">Mirror Camera / Screen</button>
    <button class="stop" onclick="stopCast()">Stop Cast</button>
    <video id="pv" autoplay muted playsinline style="width:100%;margin-top:14px;border-radius:10px;display:none"></video>
  </div>
<script>
  let timer=null, stream=null;
  if(!window.isSecureContext && {{(isTls ? "false" : "true")}}){
    document.getElementById('httpsHint').style.display='block';
  }
  function castFile(file){
    if(!file) return;
    const xhr = new XMLHttpRequest();
    xhr.open('POST', '/cast/upload?name='+encodeURIComponent(file.name)+'&type='+encodeURIComponent(file.type||'video/mp4'));
    xhr.upload.onprogress = e => {
      if(e.lengthComputable) document.getElementById('status').innerText = 'Uploading ' + file.name + ' (' + Math.round(e.loaded*100/e.total) + '%)...';
    };
    xhr.onload = () => { document.getElementById('status').innerText = xhr.status < 300 ? 'Casting ' + file.name : 'Upload failed'; };
    xhr.onerror = () => { document.getElementById('status').innerText = 'Upload failed'; };
    document.getElementById('status').innerText = 'Uploading ' + file.name + '...';
    xhr.send(file);
  }
  async function castUrl(){
    const u = document.getElementById('urlIn').value.trim();
    if(!u) return;
    const r = await fetch('/cast/url',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({url:u})});
    document.getElementById('status').innerText = r.ok ? 'Casting URL...' : 'Failed to cast URL';
  }
  async function startCast(){
    try{
      if(!navigator.mediaDevices){
        document.getElementById('httpsHint').style.display='block';
        throw new Error('Open the Secure HTTPS Mirror Portal above for live camera capture.');
      }
      stream = navigator.mediaDevices.getDisplayMedia
        ? await navigator.mediaDevices.getDisplayMedia({ video: { frameRate: 15 }, audio: false })
        : await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment', width: { ideal: 1280 } }, audio: false });
      const v=document.getElementById('pv'); v.srcObject=stream; v.style.display='block';
      document.getElementById('status').innerText='Streaming to PC...';
      const c=document.createElement('canvas'), ctx=c.getContext('2d');
      let busy=false;
      timer=setInterval(()=>{
        if(busy || !v.videoWidth) return;
        busy=true;
        c.width=Math.min(960, v.videoWidth); c.height=Math.round(c.width * v.videoHeight / v.videoWidth);
        ctx.drawImage(v,0,0,c.width,c.height);
        c.toBlob(async blob=>{
          try{ if(blob) await fetch('/cast/frame',{method:'POST',headers:{'Content-Type':'image/jpeg'},body:blob}); }
          finally{ busy=false; }
        }, 'image/jpeg', 0.72);
      }, 65);
    }catch(e){ document.getElementById('status').innerText=e.message; }
  }
  async function stopCast(){
    if(timer) clearInterval(timer);
    if(stream) stream.getTracks().forEach(t=>t.stop());
    await fetch('/cast/stop',{method:'POST'});
    document.getElementById('status').innerText='Stopped';
  }
</script>
</body>
</html>
""";

    static Dictionary<string, string> ParseQuery(string target)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int q = target.IndexOf('?');
        if (q < 0) return map;
        foreach (var pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            var k = WebUtility.UrlDecode(pair[..eq]);
            var v = WebUtility.UrlDecode(pair[(eq + 1)..]);
            map[k] = v;
        }
        return map;
    }

    async Task HandleDlnaControlAsync(Stream stream, string path, Dictionary<string, string> headers, byte[] body, string remoteIp, CancellationToken ct)
    {
        headers.TryGetValue("SOAPACTION", out var soapActionHdr);
        headers.TryGetValue("User-Agent", out var userAgent);
        var xmlBody = Encoding.UTF8.GetString(body);
        var (action, args) = DlnaRendererProtocol.ParseSoapRequest(soapActionHdr, xmlBody);

        if (path.Equals("/dlna/control/connectionmanager", StringComparison.OrdinalIgnoreCase))
        {
            string respXml = action switch
            {
                "GetProtocolInfo" => DlnaRendererProtocol.BuildSoapResponse(
                    DlnaRendererProtocol.ConnectionManagerServiceType, action,
                    ("Source", ""),
                    ("Sink", DlnaRendererProtocol.SinkProtocolInfo)),
                "GetCurrentConnectionIDs" => DlnaRendererProtocol.BuildSoapResponse(
                    DlnaRendererProtocol.ConnectionManagerServiceType, action,
                    ("ConnectionIDs", "0")),
                "GetCurrentConnectionInfo" => DlnaRendererProtocol.BuildSoapResponse(
                    DlnaRendererProtocol.ConnectionManagerServiceType, action,
                    ("RcsID", "0"),
                    ("AVTransportID", "0"),
                    ("ProtocolInfo", ""),
                    ("PeerConnectionManager", ""),
                    ("PeerConnectionID", "-1"),
                    ("Direction", "Input"),
                    ("Status", "OK")),
                _ => DlnaRendererProtocol.BuildSoapFault(401, "Invalid Action"),
            };
            await WriteHttpResponseAsync(stream, action is "GetProtocolInfo" or "GetCurrentConnectionIDs" or "GetCurrentConnectionInfo" ? 200 : 500, "text/xml; charset=utf-8", respXml, ct);
            return;
        }

        if (path.Equals("/dlna/control/renderingcontrol", StringComparison.OrdinalIgnoreCase))
        {
            string? respXml = null;
            lock (_gate)
            {
                switch (action)
                {
                    case "GetVolume":
                        respXml = DlnaRendererProtocol.BuildSoapResponse(
                            DlnaRendererProtocol.RenderingControlServiceType, action,
                            ("CurrentVolume", Math.Clamp((int)Math.Round(_volumeLevel * 100), 0, 100).ToString()));
                        break;
                    case "SetVolume":
                        if (args.TryGetValue("DesiredVolume", out var dv) && double.TryParse(dv, out var vNum))
                        {
                            _volumeLevel = Math.Clamp(vNum / 100.0, 0, 1);
                            BumpStateSeqLocked();
                        }
                        respXml = DlnaRendererProtocol.BuildSoapResponse(DlnaRendererProtocol.RenderingControlServiceType, action);
                        break;
                    case "GetMute":
                        respXml = DlnaRendererProtocol.BuildSoapResponse(
                            DlnaRendererProtocol.RenderingControlServiceType, action,
                            ("CurrentMute", _volumeMuted ? "1" : "0"));
                        break;
                    case "SetMute":
                        if (args.TryGetValue("DesiredMute", out var dm))
                        {
                            _volumeMuted = dm.Trim() is "1" or "true" or "True";
                            BumpStateSeqLocked();
                        }
                        respXml = DlnaRendererProtocol.BuildSoapResponse(DlnaRendererProtocol.RenderingControlServiceType, action);
                        break;
                }
            }
            if (respXml is not null)
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", respXml, ct);
            else
                await WriteHttpResponseAsync(stream, 500, "text/xml; charset=utf-8", DlnaRendererProtocol.BuildSoapFault(401, "Invalid Action"), ct);
            return;
        }

        if (path.Equals("/dlna/control/avtransport", StringComparison.OrdinalIgnoreCase))
        {
            if (action is "SetAVTransportURI" or "SetNextAVTransportURI")
            {
                var uriKey = action == "SetNextAVTransportURI" ? "NextURI" : "CurrentURI";
                var metaKey = action == "SetNextAVTransportURI" ? "NextURIMetaData" : "CurrentURIMetaData";
                var rawUri = args.TryGetValue(uriKey, out var uVal) ? uVal.Trim() : "";
                var rawMeta = args.TryGetValue(metaKey, out var mVal) ? mVal : "";
                var (didlTitle, didlMime, didlDur) = DlnaRendererProtocol.ParseDidlMetadata(rawMeta);
                var guessedMime = !string.IsNullOrWhiteSpace(didlMime) ? didlMime : GuessContentTypeFromUrl(rawUri, fallbackEmpty: true);

                if (string.IsNullOrWhiteSpace(guessedMime) && rawUri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    guessedMime = await ProbeUrlContentTypeAsync(rawUri, ct);
                if (string.IsNullOrWhiteSpace(guessedMime))
                    guessedMime = "application/octet-stream";

                var senderLabel = DlnaRendererProtocol.FormatDlnaSenderLabel(userAgent, remoteIp);
                var fallbackTitle = Uri.TryCreate(rawUri, UriKind.Absolute, out var pu)
                    ? Path.GetFileName(pu.AbsolutePath)
                    : "";
                var title = !string.IsNullOrWhiteSpace(didlTitle) ? didlTitle : (!string.IsNullOrWhiteSpace(fallbackTitle) ? fallbackTitle : "DLNA Media");

                if (action == "SetNextAVTransportURI")
                {
                    lock (_gate)
                    {
                        _dlnaNextUri = rawUri;
                        _dlnaNextMetaData = rawMeta;
                    }
                    await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8",
                        DlnaRendererProtocol.BuildSoapResponse(DlnaRendererProtocol.AvTransportServiceType, action), ct);
                    return;
                }

                bool openViewer = !string.IsNullOrWhiteSpace(rawUri);
                bool isImage = guessedMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
                bool fireOpen = false;
                lock (_gate)
                {
                    ResetMediaStateLocked();
                    if (openViewer)
                    {
                        fireOpen = !_sessionOpen;
                        _sessionOpen = true;
                        _activeSender = senderLabel;
                        _dlnaCurrentUri = rawUri;
                        _dlnaMetaData = rawMeta;
                        _activeMediaUrl = rawUri;
                        _activeMediaType = guessedMime;
                        _activeMediaTitle = title;
                        _mediaDurationSec = didlDur;
                        _playerState = isImage ? "PLAYING" : "PAUSED";
                        _mediaStartedUtc = isImage ? DateTime.UtcNow : default;
                    }
                    BumpStateSeqLocked();
                }
                if (openViewer)
                {
                    Log?.Invoke($"DLNA SetAVTransportURI ({guessedMime}) -> {title} ({rawUri}) from {senderLabel}");
                    if (fireOpen) SessionOpened?.Invoke(ViewerUrl!, senderLabel, false);
                    SessionUpdated?.Invoke(ViewerUrl!, title, false);
                }
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8",
                    DlnaRendererProtocol.BuildSoapResponse(DlnaRendererProtocol.AvTransportServiceType, action), ct);
                return;
            }

            if (action == "Play")
            {
                string nextUriToPromote = "";
                string nextMetaToPromote = "";
                lock (_gate)
                {
                    if (string.IsNullOrEmpty(_activeMediaUrl) && !string.IsNullOrEmpty(_dlnaNextUri))
                    {
                        nextUriToPromote = _dlnaNextUri;
                        nextMetaToPromote = _dlnaNextMetaData;
                        _dlnaNextUri = "";
                        _dlnaNextMetaData = "";
                    }
                }

                string? promotedMime = null, promotedTitle = null;
                double promotedDur = 0;
                if (!string.IsNullOrEmpty(nextUriToPromote))
                {
                    var (nTitle, nMime, nDur) = DlnaRendererProtocol.ParseDidlMetadata(nextMetaToPromote);
                    promotedMime = !string.IsNullOrWhiteSpace(nMime) ? nMime : GuessContentTypeFromUrl(nextUriToPromote, fallbackEmpty: true);
                    if (string.IsNullOrWhiteSpace(promotedMime) && nextUriToPromote.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        promotedMime = await ProbeUrlContentTypeAsync(nextUriToPromote, ct);
                    if (string.IsNullOrWhiteSpace(promotedMime))
                        promotedMime = "application/octet-stream";
                    var fallbackNextTitle = Uri.TryCreate(nextUriToPromote, UriKind.Absolute, out var npu)
                        ? Path.GetFileName(npu.AbsolutePath)
                        : "";
                    promotedTitle = !string.IsNullOrWhiteSpace(nTitle) ? nTitle : (!string.IsNullOrWhiteSpace(fallbackNextTitle) ? fallbackNextTitle : "DLNA Media");
                    promotedDur = nDur;
                }

                string sender, title;
                bool hasMedia;
                bool fireOpen = false;
                lock (_gate)
                {
                    if (!string.IsNullOrEmpty(nextUriToPromote) && string.IsNullOrEmpty(_activeMediaUrl))
                    {
                        _activeMediaUrl = nextUriToPromote;
                        _dlnaCurrentUri = nextUriToPromote;
                        _dlnaMetaData = nextMetaToPromote;
                        _activeMediaType = promotedMime ?? "application/octet-stream";
                        _activeMediaTitle = promotedTitle ?? "DLNA Media";
                        _mediaDurationSec = promotedDur;
                    }
                    if (_playerState != "PLAYING" || !string.IsNullOrEmpty(nextUriToPromote))
                    {
                        _playerState = "PLAYING";
                        _mediaStartedUtc = DateTime.UtcNow;
                        BumpStateSeqLocked();
                    }
                    sender = string.IsNullOrWhiteSpace(_activeSender) ? DlnaRendererProtocol.FormatDlnaSenderLabel(userAgent, remoteIp) : _activeSender;
                    title = string.IsNullOrWhiteSpace(_activeMediaTitle) ? "DLNA Media" : _activeMediaTitle;
                    hasMedia = !string.IsNullOrEmpty(_activeMediaUrl);
                    if (hasMedia && !_sessionOpen)
                    {
                        _sessionOpen = true;
                        fireOpen = true;
                    }
                }
                if (hasMedia)
                {
                    if (fireOpen) SessionOpened?.Invoke(ViewerUrl!, sender, false);
                    SessionUpdated?.Invoke(ViewerUrl!, title, false);
                }
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8",
                    DlnaRendererProtocol.BuildSoapResponse(DlnaRendererProtocol.AvTransportServiceType, action), ct);
                return;
            }

            if (action == "Pause")
            {
                lock (_gate)
                {
                    if (_playerState == "PLAYING" && _mediaStartedUtc != default)
                        _mediaPositionSec += Math.Max(0, (DateTime.UtcNow - _mediaStartedUtc).TotalSeconds);
                    _playerState = "PAUSED";
                    BumpStateSeqLocked();
                }
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8",
                    DlnaRendererProtocol.BuildSoapResponse(DlnaRendererProtocol.AvTransportServiceType, action), ct);
                return;
            }

            if (action == "Stop")
            {
                // Keep Cast window open across DLNA Stop so changing photos never closes/recreates WebView2.
                lock (_gate)
                {
                    ResetMediaStateLocked();
                    BumpStateSeqLocked();
                }
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8",
                    DlnaRendererProtocol.BuildSoapResponse(DlnaRendererProtocol.AvTransportServiceType, action), ct);
                return;
            }

            if (action == "Seek")
            {
                args.TryGetValue("Target", out var targetTime);
                double sec = DlnaRendererProtocol.ParseDlnaTimeSeconds(targetTime);
                lock (_gate)
                {
                    _mediaPositionSec = sec;
                    _mediaStartedUtc = DateTime.UtcNow;
                    _seekSeq++;
                    BumpStateSeqLocked();
                }
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8",
                    DlnaRendererProtocol.BuildSoapResponse(DlnaRendererProtocol.AvTransportServiceType, action), ct);
                return;
            }

            if (action == "GetTransportInfo")
            {
                string dlnaState;
                lock (_gate)
                {
                    dlnaState = _playerState switch
                    {
                        "PLAYING" => "PLAYING",
                        "PAUSED" => "PAUSED_PLAYBACK",
                        _ => "STOPPED",
                    };
                }
                var resp = DlnaRendererProtocol.BuildSoapResponse(
                    DlnaRendererProtocol.AvTransportServiceType, action,
                    ("CurrentTransportState", dlnaState),
                    ("CurrentTransportStatus", "OK"),
                    ("CurrentSpeed", "1"));
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", resp, ct);
                return;
            }

            if (action == "GetPositionInfo")
            {
                string durStr, posStr, meta, uri;
                lock (_gate)
                {
                    double current = _mediaPositionSec;
                    if (_playerState == "PLAYING" && _mediaStartedUtc != default)
                        current += Math.Max(0, (DateTime.UtcNow - _mediaStartedUtc).TotalSeconds);
                    if (_mediaDurationSec > 0) current = Math.Min(current, _mediaDurationSec);
                    durStr = DlnaRendererProtocol.FormatDlnaTime(_mediaDurationSec);
                    posStr = DlnaRendererProtocol.FormatDlnaTime(current);
                    meta = _dlnaMetaData;
                    uri = string.IsNullOrEmpty(_dlnaCurrentUri) ? _activeMediaUrl : _dlnaCurrentUri;
                }
                var resp = DlnaRendererProtocol.BuildSoapResponse(
                    DlnaRendererProtocol.AvTransportServiceType, action,
                    ("Track", string.IsNullOrEmpty(uri) ? "0" : "1"),
                    ("TrackDuration", durStr),
                    ("TrackMetaData", meta),
                    ("TrackURI", uri),
                    ("RelTime", posStr),
                    ("AbsTime", posStr),
                    ("RelCount", "2147483647"),
                    ("AbsCount", "2147483647"));
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", resp, ct);
                return;
            }

            if (action == "GetMediaInfo")
            {
                string durStr, uri, meta, nUri, nMeta;
                lock (_gate)
                {
                    durStr = DlnaRendererProtocol.FormatDlnaTime(_mediaDurationSec);
                    uri = string.IsNullOrEmpty(_dlnaCurrentUri) ? _activeMediaUrl : _dlnaCurrentUri;
                    meta = _dlnaMetaData;
                    nUri = _dlnaNextUri;
                    nMeta = _dlnaNextMetaData;
                }
                var resp = DlnaRendererProtocol.BuildSoapResponse(
                    DlnaRendererProtocol.AvTransportServiceType, action,
                    ("NrTracks", string.IsNullOrEmpty(uri) ? "0" : "1"),
                    ("MediaDuration", durStr),
                    ("CurrentURI", uri),
                    ("CurrentURIMetaData", meta),
                    ("NextURI", nUri),
                    ("NextURIMetaData", nMeta),
                    ("PlayMedium", "NETWORK"),
                    ("RecordMedium", "NOT_IMPLEMENTED"),
                    ("WriteStatus", "NOT_IMPLEMENTED"));
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", resp, ct);
                return;
            }

            if (action == "GetDeviceCapabilities")
            {
                var resp = DlnaRendererProtocol.BuildSoapResponse(
                    DlnaRendererProtocol.AvTransportServiceType, action,
                    ("PlayMedia", "NETWORK"),
                    ("RecMedia", "NOT_IMPLEMENTED"),
                    ("RecQualityModes", "NOT_IMPLEMENTED"));
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", resp, ct);
                return;
            }

            if (action == "GetCurrentTransportActions")
            {
                var resp = DlnaRendererProtocol.BuildSoapResponse(
                    DlnaRendererProtocol.AvTransportServiceType, action,
                    ("Actions", "Play,Pause,Stop,Seek,X_DLNA_SeekTime"));
                await WriteHttpResponseAsync(stream, 200, "text/xml; charset=utf-8", resp, ct);
                return;
            }
        }

        await WriteHttpResponseAsync(stream, 500, "text/xml; charset=utf-8", DlnaRendererProtocol.BuildSoapFault(401, "Invalid Action"), ct);
    }

    static async Task<string> ProbeUrlContentTypeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await DlnaHeadProbe.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return "";
            var ctVal = resp.Content.Headers.ContentType?.MediaType;
            return string.IsNullOrWhiteSpace(ctVal) ? "" : ctVal.Trim();
        }
        catch
        {
            return "";
        }
    }

    static string GuessContentTypeFromUrl(string url, bool fallbackEmpty = false)
    {
        var lower = url.Split('?')[0].ToLowerInvariant();
        if (lower.EndsWith(".jpg") || lower.EndsWith(".jpeg")) return "image/jpeg";
        if (lower.EndsWith(".png")) return "image/png";
        if (lower.EndsWith(".webp")) return "image/webp";
        if (lower.EndsWith(".gif")) return "image/gif";
        if (lower.EndsWith(".bmp")) return "image/bmp";
        if (lower.EndsWith(".heic") || lower.EndsWith(".heif")) return "image/heic";
        if (lower.EndsWith(".mp3")) return "audio/mpeg";
        if (lower.EndsWith(".wav")) return "audio/wav";
        if (lower.EndsWith(".flac")) return "audio/flac";
        if (lower.EndsWith(".aac") || lower.EndsWith(".m4a")) return "audio/mp4";
        if (lower.EndsWith(".ogg") || lower.EndsWith(".opus")) return "audio/ogg";
        if (lower.EndsWith(".m3u8")) return "application/vnd.apple.mpegurl";
        if (lower.EndsWith(".webm")) return "video/webm";
        if (lower.EndsWith(".mkv")) return "video/x-matroska";
        if (lower.EndsWith(".mov")) return "video/quicktime";
        if (lower.EndsWith(".mp4") || lower.EndsWith(".m4v") || lower.EndsWith(".ts")) return "video/mp4";
        return fallbackEmpty ? "" : "video/mp4";
    }

    // ------------------------------------------------------------------ SSDP / DIAL + DLNA MediaRenderer:1 (1900)

    readonly HashSet<(int IfIndex, IPAddress Addr)> _joinedSsdp = [];

    void StartSsdpLocked(CancellationToken ct)
    {
        try
        {
            var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            sock.ExclusiveAddressUse = false;
            sock.Bind(new IPEndPoint(IPAddress.Any, SsdpPort));
            try
            {
                sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 4);
                sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
                _joinedSsdp.Clear();
                RefreshSsdpMembershipLocked(sock);
            }
            catch { }
            _ssdpSock = sock;
            SendSsdpNotify(sock, alive: true);
            _ = Task.Run(() => SsdpLoop(sock, ct), ct);
        }
        catch { }
    }

    void RefreshSsdpMembershipLocked(Socket sock)
    {
        var current = LanNetworkHelper.GetLanAddresses()
            .Select(a => (a.InterfaceIndex, a.Address))
            .ToHashSet();

        foreach (var stale in _joinedSsdp.Where(j => !current.Contains(j)).ToList())
        {
            try { sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DropMembership, new MulticastOption(SsdpGroup, stale.Addr)); }
            catch { }
            _joinedSsdp.Remove(stale);
        }

        foreach (var entry in current)
        {
            if (_joinedSsdp.Contains(entry)) continue;
            try
            {
                sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(SsdpGroup, entry.Address));
                _joinedSsdp.Add(entry);
            }
            catch { }
        }
    }

    async Task SsdpLoop(Socket sock, CancellationToken ct)
    {
        var buf = new byte[4096];
        var lastNotify = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                int ssdpDrained = 0;
                while (sock.Available > 0 && ssdpDrained++ < 24 && !ct.IsCancellationRequested)
                {
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n = sock.ReceiveFrom(buf, ref ep);
                    var req = Encoding.ASCII.GetString(buf, 0, n);
                    if (req.StartsWith("M-SEARCH", StringComparison.OrdinalIgnoreCase))
                    {
                        string stHdr = "";
                        foreach (var line in req.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (line.StartsWith("ST:", StringComparison.OrdinalIgnoreCase))
                            {
                                stHdr = line[3..].Trim();
                                break;
                            }
                        }

                        if (stHdr.Contains("dial:1", StringComparison.OrdinalIgnoreCase))
                        {
                            var st = stHdr.Contains("service:dial:1", StringComparison.OrdinalIgnoreCase)
                                ? "urn:dial-multiscreen-org:service:dial:1"
                                : "urn:dial-multiscreen-org:device:dial:1";
                            var dialResp =
                                "HTTP/1.1 200 OK\r\n" +
                                "CACHE-CONTROL: max-age=1800\r\n" +
                                "EXT:\r\n" +
                                $"LOCATION: http://{_lanIp}:{_httpPort}/ssdp/device-desc.xml\r\n" +
                                "SERVER: Windows/11 UPnP/1.1 AiroNotch/1.0\r\n" +
                                $"ST: {st}\r\n" +
                                $"USN: uuid:{_deviceId}::{st}\r\n" +
                                "\r\n";
                            sock.SendTo(Encoding.ASCII.GetBytes(dialResp), ep);
                        }

                        foreach (var (st, usn) in DlnaRendererProtocol.ResolveSsdpSearchTargets(stHdr, _dlnaUuid))
                        {
                            var dlnaResp =
                                "HTTP/1.1 200 OK\r\n" +
                                "CACHE-CONTROL: max-age=1800\r\n" +
                                "EXT:\r\n" +
                                $"LOCATION: http://{_lanIp}:{_httpPort}/dlna/device.xml\r\n" +
                                "SERVER: Windows/11 UPnP/1.0 DLNADOC/1.50 AiroNotch/1.0\r\n" +
                                $"ST: {st}\r\n" +
                                $"USN: {usn}\r\n" +
                                "\r\n";
                            sock.SendTo(Encoding.ASCII.GetBytes(dlnaResp), ep);
                        }
                    }
                }
                if ((DateTime.UtcNow - lastNotify).TotalSeconds >= 18)
                {
                    lastNotify = DateTime.UtcNow;
                    lock (_gate)
                    {
                        if (_ssdpSock == sock) RefreshSsdpMembershipLocked(sock);
                    }
                    SendSsdpNotify(sock, alive: true);
                }
                await Task.Delay(80, ct);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    void SendSsdpNotify(Socket sock, bool alive)
    {
        var nts = alive ? "ssdp:alive" : "ssdp:byebye";
        var targets = new List<byte[]>();
        foreach (var rawNt in DlnaRendererProtocol.RendererNotificationTypes)
        {
            var nt = rawNt == "__UUID__" ? $"uuid:{_dlnaUuid}" : rawNt;
            var usn = rawNt == "__UUID__" ? $"uuid:{_dlnaUuid}" : $"uuid:{_dlnaUuid}::{nt}";
            var notify = alive
                ? "NOTIFY * HTTP/1.1\r\n" +
                  $"HOST: 239.255.255.250:{SsdpPort}\r\n" +
                  "CACHE-CONTROL: max-age=1800\r\n" +
                  $"LOCATION: http://{_lanIp}:{_httpPort}/dlna/device.xml\r\n" +
                  $"NT: {nt}\r\n" +
                  $"NTS: {nts}\r\n" +
                  "SERVER: Windows/11 UPnP/1.0 DLNADOC/1.50 AiroNotch/1.0\r\n" +
                  $"USN: {usn}\r\n" +
                  "\r\n"
                : "NOTIFY * HTTP/1.1\r\n" +
                  $"HOST: 239.255.255.250:{SsdpPort}\r\n" +
                  $"NT: {nt}\r\n" +
                  $"NTS: {nts}\r\n" +
                  $"USN: {usn}\r\n" +
                  "\r\n";
            targets.Add(Encoding.ASCII.GetBytes(notify));
        }

        if (alive)
        {
            foreach (var dialNt in new[] { "urn:dial-multiscreen-org:device:dial:1", "urn:dial-multiscreen-org:service:dial:1" })
            {
                var notify =
                    "NOTIFY * HTTP/1.1\r\n" +
                    $"HOST: 239.255.255.250:{SsdpPort}\r\n" +
                    "CACHE-CONTROL: max-age=1800\r\n" +
                    $"LOCATION: http://{_lanIp}:{_httpPort}/ssdp/device-desc.xml\r\n" +
                    $"NT: {dialNt}\r\n" +
                    "NTS: ssdp:alive\r\n" +
                    "SERVER: Windows/11 UPnP/1.1 AiroNotch/1.0\r\n" +
                    $"USN: uuid:{_deviceId}::{dialNt}\r\n" +
                    "\r\n";
                targets.Add(Encoding.ASCII.GetBytes(notify));
            }
        }

        var ifaces = LanNetworkHelper.GetLanAddresses().Select(a => a.Address).Distinct().ToList();
        if (ifaces.Count == 0 && IPAddress.TryParse(_lanIp, out var fallbackIp)) ifaces.Add(fallbackIp);
        var ssdpEp = new IPEndPoint(SsdpGroup, SsdpPort);
        foreach (var addr in ifaces)
        {
            try
            {
                if (!IPAddress.IsLoopback(addr))
                    sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, addr.GetAddressBytes());
                foreach (var pkt in targets)
                    sock.SendTo(pkt, ssdpEp);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ mDNS (_googlecast._tcp.local)

    readonly HashSet<(int IfIndex, IPAddress Addr)> _joinedMdns = [];

    void StartMdnsLocked(CancellationToken ct)
    {
        try
        {
            var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            sock.ExclusiveAddressUse = false;
            sock.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            try
            {
                sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
                _joinedMdns.Clear();
                RefreshMdnsMembershipLocked(sock);
            }
            catch { }
            sock.ReceiveTimeout = 600;
            _mdnsSock = sock;
            SendCastAnnounceLocked(ttl: 120);
            _ = Task.Run(() => MdnsLoop(sock, ct), ct);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Cast mDNS skipped: {ex.Message}");
        }
    }

    void RefreshMdnsMembershipLocked(Socket sock)
    {
        var current = LanNetworkHelper.GetLanAddresses()
            .Select(a => (a.InterfaceIndex, a.Address))
            .ToHashSet();

        foreach (var stale in _joinedMdns.Where(j => !current.Contains(j)).ToList())
        {
            try { sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DropMembership, new MulticastOption(MdnsGroup, stale.Addr)); }
            catch { }
            _joinedMdns.Remove(stale);
        }

        foreach (var entry in current)
        {
            if (_joinedMdns.Contains(entry)) continue;
            try
            {
                sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(MdnsGroup, entry.Address));
                _joinedMdns.Add(entry);
            }
            catch { }
        }
    }

    async Task MdnsLoop(Socket sock, CancellationToken ct)
    {
        var buf = new byte[4096];
        var lastAnnounce = DateTime.UtcNow;
        var castHostLabel = $"{SettingsStore.SanitizeMdnsLabel(_deviceName)}-cast";
        var instancePrefix = $"AiroNotch-{_deviceId[..6]}";
        while (!ct.IsCancellationRequested)
        {
            try
            {
                int mdnsDrained = 0;
                while (sock.Available > 0 && mdnsDrained++ < 24 && !ct.IsCancellationRequested)
                {
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n = sock.ReceiveFrom(buf, ref ep);
                    if (n > 12 && (buf[2] & 0x80) == 0)
                    {
                        var text = Encoding.ASCII.GetString(buf, 12, n - 12);
                        if (text.Contains("googlecast", StringComparison.OrdinalIgnoreCase) ||
                            text.Contains("_services", StringComparison.OrdinalIgnoreCase) ||
                            text.Contains(castHostLabel, StringComparison.OrdinalIgnoreCase) ||
                            text.Contains(instancePrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            lock (_gate) SendCastAnnounceLocked(ttl: 120);
                        }
                    }
                }
                if ((DateTime.UtcNow - lastAnnounce).TotalSeconds >= 2.0)
                {
                    lastAnnounce = DateTime.UtcNow;
                    lock (_gate)
                    {
                        if (_mdnsSock == sock) RefreshMdnsMembershipLocked(sock);
                        SendCastAnnounceLocked(ttl: 120);
                    }
                }
                await Task.Delay(120, ct);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    public byte[] BuildMdnsAnnouncePacket(IPAddress address, uint ttl = 120)
    {
        using var ms = new MemoryStream();
        Span<byte> hdr = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(hdr[2..4], 0x8400);
        BinaryPrimitives.WriteUInt16BigEndian(hdr[6..8], 5);
        ms.Write(hdr);

        var serviceType = "_googlecast._tcp.local";
        var instance = $"AiroNotch-{_deviceId[..6]}._googlecast._tcp.local";
        var host = $"{SettingsStore.SanitizeMdnsLabel(_deviceName)}-cast.local";

        WriteName(ms, "_services._dns-sd._udp.local");
        WriteRRecordHeader(ms, 12, 0x0001, ttl, out var sdLenPos);
        long sdStart = ms.Position;
        WriteName(ms, serviceType);
        PatchLen(ms, sdLenPos, (ushort)(ms.Position - sdStart));

        WriteName(ms, serviceType);
        WriteRRecordHeader(ms, 12, 0x0001, ttl, out var ptrLenPos);
        long ptrStart = ms.Position;
        WriteName(ms, instance);
        PatchLen(ms, ptrLenPos, (ushort)(ms.Position - ptrStart));

        WriteName(ms, instance);
        WriteRRecordHeader(ms, 33, 0x8001, ttl, out var srvLenPos);
        long srvStart = ms.Position;
        Span<byte> srvPrefix = stackalloc byte[6];
        BinaryPrimitives.WriteUInt16BigEndian(srvPrefix[4..6], (ushort)_tlsPort);
        ms.Write(srvPrefix);
        WriteName(ms, host);
        PatchLen(ms, srvLenPos, (ushort)(ms.Position - srvStart));

        WriteName(ms, instance);
        WriteRRecordHeader(ms, 16, 0x8001, ttl, out var txtLenPos);
        long txtStart = ms.Position;
        var bs = _deviceId.Length >= 12 ? _deviceId[..12].ToUpperInvariant() : _deviceId.ToUpperInvariant();
        foreach (var kv in new[]
        {
            $"id={_deviceId}",
            $"cd={_deviceId}",
            "ve=05",
            "md=AiroNotch Cast",
            $"fn={_deviceName}",
            "ca=4101",
            $"st={(string.IsNullOrEmpty(_activeSender) ? "0" : "1")}",
            $"bs={bs}",
            "ic=/setup/icon.png",
            "nf=1",
            $"rs={(string.IsNullOrEmpty(_activeMediaTitle) ? "" : _activeMediaTitle)}",
        })
        {
            var b = Encoding.UTF8.GetBytes(kv);
            int len = Math.Min(255, b.Length);
            ms.WriteByte((byte)len);
            ms.Write(b, 0, len);
        }
        PatchLen(ms, txtLenPos, (ushort)(ms.Position - txtStart));

        WriteName(ms, host);
        WriteRRecordHeader(ms, 1, 0x8001, ttl, out var aLenPos);
        ms.Write(address.GetAddressBytes());
        PatchLen(ms, aLenPos, 4);

        return ms.ToArray();
    }

    void SendCastAnnounceLocked(uint ttl)
    {
        if (_mdnsSock is null || !IPAddress.TryParse(_lanIp, out var fallbackIp)) return;
        try
        {
            var targets = LanNetworkHelper.GetLanAddresses().Select(a => a.Address).Distinct().ToList();
            if (targets.Count == 0) targets.Add(fallbackIp);
            foreach (var addr in targets)
            {
                try
                {
                    var pkt = BuildMdnsAnnouncePacket(addr, ttl);
                    if (!IPAddress.IsLoopback(addr))
                        _mdnsSock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, addr.GetAddressBytes());
                    _mdnsSock.SendTo(pkt, new IPEndPoint(MdnsGroup, MdnsPort));
                }
                catch { }
            }
        }
        catch { }
    }

    static void WriteName(Stream s, string name)
    {
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var b = Encoding.UTF8.GetBytes(label);
            int n = Math.Min(63, b.Length);
            s.WriteByte((byte)n);
            s.Write(b, 0, n);
        }
        s.WriteByte(0);
    }

    static void WriteRRecordHeader(Stream s, ushort type, ushort rrClass, uint ttl, out long lenPos)
    {
        Span<byte> meta = stackalloc byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(meta[0..2], type);
        BinaryPrimitives.WriteUInt16BigEndian(meta[2..4], rrClass);
        BinaryPrimitives.WriteUInt32BigEndian(meta[4..8], ttl);
        lenPos = s.Position + 8;
        s.Write(meta);
    }

    static void PatchLen(Stream s, long pos, ushort len)
    {
        long cur = s.Position;
        s.Position = pos;
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, len);
        s.Write(b);
        s.Position = cur;
    }

    void StopLocked()
    {
        bool wasRunning = IsRunning;
        try { if (_mdnsSock is not null) SendCastAnnounceLocked(ttl: 0); } catch { }
        try { if (_ssdpSock is not null) SendSsdpNotify(_ssdpSock, alive: false); } catch { }
        try { _cts?.Cancel(); } catch { }
        try { _tlsListener?.Stop(); } catch { }
        try { _httpListener?.Stop(); } catch { }
        try { _httpsListener?.Stop(); } catch { }
        try { _mdnsSock?.Close(); } catch { }
        try { _ssdpSock?.Close(); } catch { }
        foreach (var c in _clients.ToList()) { try { c.Dispose(); } catch { } }
        _clients.Clear();
        _cts = null;
        _tlsListener = null;
        _httpListener = null;
        _httpsListener = null;
        _mdnsSock = null;
        _ssdpSock = null;
        _configKey = "";
        _sessionOpen = false;
        _activeSender = "";
        _activeSessionId = "";
        ResetMediaStateLocked();
        BumpStateSeqLocked();
        if (wasRunning) SessionEnded?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate) StopLocked();
        _rsaKey?.Dispose();
        _cert?.Dispose();
    }
}
