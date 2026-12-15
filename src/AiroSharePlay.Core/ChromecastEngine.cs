using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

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

    readonly object _gate = new();
    readonly List<TcpClient> _clients = [];
    TcpListener? _tlsListener;
    TcpListener? _httpListener;
    Socket? _mdnsSock;
    Socket? _ssdpSock;
    CancellationTokenSource? _cts;
    X509Certificate2? _cert;
    RSA? _rsaKey;

    string _configKey = "";
    string _deviceName = Environment.MachineName;
    string _deviceId = "";
    string _lanIp = "127.0.0.1";
    int _tlsPort = 8009;
    int _httpPort = 8008;
    double _volumeLevel = 0.85;
    bool _volumeMuted;

    string _activeSender = "";
    string _activeAppId = "";
    string _activeSessionId = "";
    string _activeMediaUrl = "";
    string _activeMediaTitle = "";
    string _activeMediaType = "";
    string _playerState = "IDLE"; // IDLE | PLAYING | PAUSED
    double _mediaPositionSec;
    string _lastWebFrameDataUrl = "";
    byte[]? _uploadedMediaBytes;
    string _uploadedMediaType = "application/octet-stream";
    long _stateSeq;

    public bool IsRunning => _tlsListener is not null && _cts is { IsCancellationRequested: false };
    public int TlsPort => _tlsPort;
    public int HttpPort => _httpPort;
    public string ActiveLanIp => _lanIp;
    public string? ViewerUrl => IsRunning ? $"http://127.0.0.1:{_httpPort}/cast?viewer=1" : null;
    public string? CompanionSenderUrl => IsRunning ? $"http://{_lanIp}:{_httpPort}/cast?sender=1" : null;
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
            _configKey = key;

            try
            {
                EnsureCertificate();
                _cts = new CancellationTokenSource();
                var token = _cts.Token;

                (_tlsListener, _tlsPort) = BindTcpWithFallback(wantPort);
                (_httpListener, _httpPort) = BindTcpWithFallback(wantPort == 8009 ? 8008 : wantPort - 1);

                StartMdnsLocked(token);
                StartSsdpLocked(token);
                _ = Task.Run(() => AcceptTlsLoop(_tlsListener, token), token);
                _ = Task.Run(() => AcceptHttpLoop(_httpListener, token), token);

                Log?.Invoke($"Chromecast receiver listening on {_lanIp}:{_tlsPort} (player http://127.0.0.1:{_httpPort}/cast)");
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
            hadSession = !string.IsNullOrEmpty(_activeSender) || !string.IsNullOrEmpty(_activeMediaUrl);
            _activeSender = "";
            _activeAppId = "";
            _activeSessionId = "";
            _activeMediaUrl = "";
            _activeMediaTitle = "";
            _activeMediaType = "";
            _playerState = "IDLE";
            _mediaPositionSec = 0;
            _lastWebFrameDataUrl = "";
            _uploadedMediaBytes = null;
            _stateSeq++;
            foreach (var c in _clients.ToList())
            {
                try { c.Close(); } catch { }
            }
            _clients.Clear();
        }
        if (hadSession) SessionEnded?.Invoke();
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

    void EnsureCertificate()
    {
        if (_cert is not null && _rsaKey is not null) return;
        _rsaKey = RSA.Create(2048);
        var req = new CertificateRequest("CN=AiroSharePlay Cast", _rsaKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        var created = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        // On Windows Schannel, export + re-import PFX with Exportable key storage so SslStream can read private key reliably.
        _cert = new X509Certificate2(created.Export(X509ContentType.Pfx));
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
                        _activeAppId = appId;
                        _activeSessionId = Guid.NewGuid().ToString("D");
                        if (string.IsNullOrWhiteSpace(_activeSender)) _activeSender = $"Cast ({remoteIp})";
                        _stateSeq++;
                    }
                    Log?.Invoke($"CastV2 LAUNCH app={appId} from {remoteIp}");
                    SessionOpened?.Invoke(ViewerUrl!, _activeSender, false);
                    await SendJsonAsync(stream, "receiver-0", msg.SourceId, msg.Namespace, BuildReceiverStatusJson(reqId), ct);
                }
                else if (type == "STOP")
                {
                    EndSession();
                    await SendJsonAsync(stream, "receiver-0", msg.SourceId, msg.Namespace, BuildReceiverStatusJson(reqId), ct);
                }
                else if (type == "SET_VOLUME")
                {
                    lock (_gate)
                    {
                        if (obj?["volume"]?["level"] is JsonValue lv && lv.TryGetValue<double>(out var lvl))
                            _volumeLevel = Math.Clamp(lvl, 0, 1);
                        if (obj?["volume"]?["muted"] is JsonValue mv && mv.TryGetValue<bool>(out var muted))
                            _volumeMuted = muted;
                        _stateSeq++;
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

                if (type == "LOAD")
                {
                    var contentId = (string?)obj?["media"]?["contentId"] ?? "";
                    var contentType = (string?)obj?["media"]?["contentType"] ?? "video/mp4";
                    var title = (string?)obj?["media"]?["metadata"]?["title"] ?? Path.GetFileName(contentId);
                    lock (_gate)
                    {
                        _activeMediaUrl = contentId;
                        _activeMediaType = contentType;
                        _activeMediaTitle = string.IsNullOrWhiteSpace(title) ? "Cast Stream" : title;
                        _playerState = "PLAYING";
                        _mediaPositionSec = (double?)obj?["currentTime"] ?? 0;
                        if (string.IsNullOrWhiteSpace(_activeSender)) _activeSender = $"Cast ({remoteIp})";
                        _stateSeq++;
                    }
                    Log?.Invoke($"CastV2 LOAD {contentType} -> {_activeMediaTitle}");
                    SessionOpened?.Invoke(ViewerUrl!, _activeSender, false);
                    SessionUpdated?.Invoke(ViewerUrl!, _activeMediaTitle, false);
                }
                else if (type == "PLAY") { lock (_gate) { _playerState = "PLAYING"; _stateSeq++; } }
                else if (type == "PAUSE") { lock (_gate) { _playerState = "PAUSED"; _stateSeq++; } }
                else if (type == "SEEK") { lock (_gate) { _mediaPositionSec = (double?)obj?["currentTime"] ?? _mediaPositionSec; _stateSeq++; } }
                else if (type == "STOP") { EndSession(); }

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
        };
        if (!string.IsNullOrEmpty(_activeSessionId))
        {
            status["applications"] = new JsonArray
            {
                new JsonObject
                {
                    ["appId"] = string.IsNullOrEmpty(_activeAppId) ? "CC1AD845" : _activeAppId,
                    ["displayName"] = string.IsNullOrWhiteSpace(_activeMediaTitle) ? "AiroSharePlay Cast" : _activeMediaTitle,
                    ["sessionId"] = _activeSessionId,
                    ["statusText"] = _playerState,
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

    JsonObject BuildMediaStatusJson(int reqId) => new()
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
                ["currentTime"] = _mediaPositionSec,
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

    static byte[] BuildDeviceAuthResponse(X509Certificate2 cert, RSA rsa, byte[] challengePayload)
    {
        // Inner AuthResponse { signature(1), client_auth_certificate(2) } -> wrapped inside DeviceAuthMessage.response(field 2)
        var certDer = cert.Export(X509ContentType.Cert);
        var sig = rsa.SignData(challengePayload.Length > 0 ? challengePayload : [0], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var inner = new MemoryStream();
        WriteBytesField(inner, 1, sig);
        WriteBytesField(inner, 2, certDer);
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

    // ------------------------------------------------------------------ HTTP 8008 Player, DIAL & Android Companion Portal

    async Task AcceptHttpLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleHttpClientAsync(client, ct), ct);
        }
    }

    async Task HandleHttpClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using var owned = client;
            using var stream = client.GetStream();
            var raw = await ReadHttpRequestAsync(stream, ct);
            if (raw is null) return;

            var (method, target, body) = raw.Value;
            var path = target.Split('?')[0];

            if (method == "GET" && path == "/setup/eureka_info")
            {
                var info = new JsonObject
                {
                    ["name"] = _deviceName,
                    ["cast_build_revision"] = "1.56.281627",
                    ["version"] = 12,
                    ["ip_address"] = _lanIp,
                    ["device_info"] = new JsonObject
                    {
                        ["model_name"] = "AiroSharePlay Cast",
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
                string json;
                lock (_gate)
                {
                    json = JsonSerializer.Serialize(new
                    {
                        seq = _stateSeq,
                        sender = _activeSender,
                        title = _activeMediaTitle,
                        url = _activeMediaUrl,
                        contentType = _activeMediaType,
                        playerState = _playerState,
                        position = _mediaPositionSec,
                        muted = _volumeMuted,
                        volume = _volumeLevel,
                        frame = _lastWebFrameDataUrl,
                    });
                }
                await WriteHttpResponseAsync(stream, 200, "application/json", json, ct);
                return;
            }

            if (method == "POST" && path == "/cast/frame")
            {
                var frameStr = Encoding.UTF8.GetString(body).Trim();
                bool firstOpen;
                lock (_gate)
                {
                    firstOpen = string.IsNullOrEmpty(_activeSender);
                    if (firstOpen) _activeSender = "Android Browser Cast";
                    _lastWebFrameDataUrl = frameStr;
                    _playerState = "PLAYING";
                    _stateSeq++;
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
                lock (_gate)
                {
                    _uploadedMediaBytes = body;
                    _uploadedMediaType = string.IsNullOrWhiteSpace(contentType) ? "video/mp4" : contentType;
                    _lastWebFrameDataUrl = "";
                    _activeMediaUrl = $"/cast/media/current?seq={_stateSeq + 1}";
                    _activeMediaTitle = string.IsNullOrWhiteSpace(fileName) ? "Cast Media" : fileName;
                    _activeMediaType = _uploadedMediaType;
                    _playerState = "PLAYING";
                    if (string.IsNullOrWhiteSpace(_activeSender)) _activeSender = "Android Cast";
                    _stateSeq++;
                }
                SessionOpened?.Invoke(ViewerUrl!, _activeSender, false);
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
                lock (_gate)
                {
                    _uploadedMediaBytes = null;
                    _lastWebFrameDataUrl = "";
                    _activeMediaUrl = mediaUrl;
                    _activeMediaTitle = "Cast Stream";
                    _activeMediaType = GuessContentTypeFromUrl(mediaUrl);
                    _playerState = "PLAYING";
                    if (string.IsNullOrWhiteSpace(_activeSender)) _activeSender = "Android Cast";
                    _stateSeq++;
                }
                SessionOpened?.Invoke(ViewerUrl!, _activeSender, false);
                SessionUpdated?.Invoke(ViewerUrl!, _activeMediaTitle, false);
                await WriteHttpResponseAsync(stream, 200, "application/json", """{"ok":true}""", ct);
                return;
            }

            if (method == "GET" && path == "/cast/media/current")
            {
                byte[]? bytes;
                string ctype;
                lock (_gate)
                {
                    bytes = _uploadedMediaBytes;
                    ctype = _uploadedMediaType;
                }
                if (bytes is null || bytes.Length == 0)
                {
                    await WriteHttpResponseAsync(stream, 404, "text/plain", "No media", ct);
                    return;
                }
                var hdr = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: {ctype}\r\nContent-Length: {bytes.Length}\r\nAccept-Ranges: bytes\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(hdr, ct);
                await stream.WriteAsync(bytes, ct);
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
                    senderMode ? BuildAndroidSenderHtml() : BuildViewerHtml(), ct);
                return;
            }

            await WriteHttpResponseAsync(stream, 404, "text/plain", "Not found", ct);
        }
        catch { }
    }

    static int FindHeaderEnd(MemoryStream ms) =>
        ms.GetBuffer().AsSpan(0, (int)ms.Length).IndexOf("\r\n\r\n"u8);

    static async Task<(string Method, string Target, byte[] Body)?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[4096];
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
        int contentLen = 0;
        foreach (var line in lines.Skip(1))
        {
            int c = line.IndexOf(':');
            if (c > 0 && line[..c].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line[(c + 1)..].Trim(), out contentLen);
        }

        int bodyStart = hdrEnd + 4;
        var bodyMs = new MemoryStream();
        if (all.Length > bodyStart) bodyMs.Write(all, bodyStart, all.Length - bodyStart);
        int targetLen = Math.Min(contentLen, 150 * 1024 * 1024);
        while (bodyMs.Length < targetLen)
        {
            int n = await stream.ReadAsync(buf, ct);
            if (n <= 0) break;
            bodyMs.Write(buf, 0, n);
        }
        return (first[0], first[1], bodyMs.ToArray());
    }

    static async Task WriteHttpResponseAsync(NetworkStream s, int code, string contentType, string body, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var hdr = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code} OK\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n");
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
  #idle{text-align:center;max-width:440px;padding:24px}
  .pill{display:inline-block;padding:6px 14px;border-radius:99px;background:rgba(48,209,88,0.16);color:#30D158;font-size:12px;font-weight:600;margin-bottom:12px}
  h2{margin:0 0 8px;font-size:20px} p{color:#9ca3af;font-size:13px;line-height:1.5}
  code{background:rgba(255,255,255,0.1);padding:4px 8px;border-radius:6px;font-size:12px;color:#e5e7eb}
</style>
</head>
<body>
  <div id="idle">
    <div class="pill">Chromecast Receiver Active</div>
    <h2>{{WebUtility.HtmlEncode(_deviceName)}}</h2>
    <p>Cast media from Android Chrome, VLC, or Cast-supported apps on the same Wi-Fi.<br><br>For live Android browser/screen mirror, open on your phone:<br><code>http://{{_lanIp}}:{{_httpPort}}/cast?sender=1</code></p>
  </div>
  <video id="vid" controls autoplay playsinline></video>
  <img id="frame" />
<script>
  let lastSeq = -1, lastUrl = "";
  async function tick(){
    try{
      const r = await fetch('/cast/state');
      const s = await r.json();
      if(s.seq !== lastSeq){
        lastSeq = s.seq;
        const vid = document.getElementById('vid'), fr = document.getElementById('frame'), idle = document.getElementById('idle');
        if(s.frame){
          idle.style.display='none'; vid.style.display='none';
          fr.style.display='block'; fr.src = s.frame;
        } else if(s.url && (s.contentType || '').startsWith('image/')){
          idle.style.display='none'; vid.pause(); vid.style.display='none';
          fr.style.display='block'; fr.src = s.url;
        } else if(s.url){
          idle.style.display='none'; fr.style.display='none';
          vid.style.display='block';
          if(lastUrl !== s.url){ lastUrl = s.url; vid.src = s.url; }
          if(s.playerState === 'PAUSED') vid.pause(); else vid.play().catch(()=>{});
        } else {
          vid.pause(); vid.style.display='none'; fr.style.display='none'; idle.style.display='block'; lastUrl='';
        }
      }
    }catch{}
    setTimeout(tick, 180);
  }
  tick();
</script>
</body>
</html>
""";

    string BuildAndroidSenderHtml() => $$"""
<!doctype html>
<html>
<head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Cast to {{WebUtility.HtmlEncode(_deviceName)}}</title>
<style>
  body{margin:0;padding:24px;background:#090d16;color:#f8fafc;font-family:system-ui,sans-serif;text-align:center}
  .card{max-width:420px;margin:auto;background:#111827;border:1px solid #1f2937;border-radius:18px;padding:22px}
  button{background:#30D158;color:#052e16;border:0;border-radius:12px;padding:12px 18px;font-weight:700;font-size:15px;width:100%;margin-top:12px}
  button.stop{background:#ef4444;color:#fff}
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
    <button onclick="startCast()" style="background:#2563eb;color:#fff">Mirror Camera / Screen</button>
    <button class="stop" onclick="stopCast()">Stop Cast</button>
    <video id="pv" autoplay muted playsinline style="width:100%;margin-top:14px;border-radius:10px;display:none"></video>
  </div>
<script>
  let timer=null, stream=null;
  async function castFile(file){
    if(!file) return;
    document.getElementById('status').innerText='Uploading ' + file.name + '...';
    const r = await fetch('/cast/upload?name='+encodeURIComponent(file.name)+'&type='+encodeURIComponent(file.type||'video/mp4'),{method:'POST',body:file});
    document.getElementById('status').innerText = r.ok ? 'Casting ' + file.name : 'Upload failed';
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
        throw new Error('Browser blocked camera/screen capture on HTTP. Use "Cast Video / Photo / Audio" above.');
      }
      stream = navigator.mediaDevices.getDisplayMedia
        ? await navigator.mediaDevices.getDisplayMedia({video:{frameRate:15},audio:false})
        : await navigator.mediaDevices.getUserMedia({video:{facingMode:'environment'},audio:false});
      const v=document.getElementById('pv'); v.srcObject=stream; v.style.display='block';
      document.getElementById('status').innerText='Streaming to PC...';
      const c=document.createElement('canvas'), ctx=c.getContext('2d');
      timer=setInterval(async()=>{
        if(!v.videoWidth) return;
        c.width=Math.min(720, v.videoWidth); c.height=Math.round(c.width * v.videoHeight / v.videoWidth);
        ctx.drawImage(v,0,0,c.width,c.height);
        await fetch('/cast/frame',{method:'POST',body:c.toDataURL('image/jpeg',0.68)});
      }, 90);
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

    static string GuessContentTypeFromUrl(string url)
    {
        var lower = url.Split('?')[0].ToLowerInvariant();
        if (lower.EndsWith(".jpg") || lower.EndsWith(".jpeg")) return "image/jpeg";
        if (lower.EndsWith(".png")) return "image/png";
        if (lower.EndsWith(".webp")) return "image/webp";
        if (lower.EndsWith(".gif")) return "image/gif";
        if (lower.EndsWith(".mp3")) return "audio/mpeg";
        if (lower.EndsWith(".wav")) return "audio/wav";
        return "video/mp4";
    }

    // ------------------------------------------------------------------ SSDP / DIAL (1900)

    void StartSsdpLocked(CancellationToken ct)
    {
        try
        {
            var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            sock.ExclusiveAddressUse = false;
            sock.Bind(new IPEndPoint(IPAddress.Any, SsdpPort));
            foreach (var lan in LanNetworkHelper.GetLanAddresses())
            {
                try { sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(SsdpGroup, lan.Address)); }
                catch { }
            }
            _ssdpSock = sock;
            _ = Task.Run(() => SsdpLoop(sock, ct), ct);
        }
        catch { }
    }

    async Task SsdpLoop(Socket sock, CancellationToken ct)
    {
        var buf = new byte[2048];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (sock.Available > 0)
                {
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n = sock.ReceiveFrom(buf, ref ep);
                    var req = Encoding.ASCII.GetString(buf, 0, n);
                    if (req.StartsWith("M-SEARCH", StringComparison.OrdinalIgnoreCase) &&
                        (req.Contains("dial:1", StringComparison.OrdinalIgnoreCase) ||
                         req.Contains("ssdp:all", StringComparison.OrdinalIgnoreCase) ||
                         req.Contains("upnp:rootdevice", StringComparison.OrdinalIgnoreCase)))
                    {
                        var st = req.Contains("dial:1", StringComparison.OrdinalIgnoreCase)
                            ? "urn:dial-multiscreen-org:service:dial:1"
                            : "upnp:rootdevice";
                        var resp =
                            "HTTP/1.1 200 OK\r\n" +
                            "CACHE-CONTROL: max-age=1800\r\n" +
                            "EXT:\r\n" +
                            $"LOCATION: http://{_lanIp}:{_httpPort}/ssdp/device-desc.xml\r\n" +
                            "SERVER: Windows/11 UPnP/1.1 AiroNotch/1.0\r\n" +
                            $"ST: {st}\r\n" +
                            $"USN: uuid:{_deviceId}::{st}\r\n" +
                            "\r\n";
                        var bytes = Encoding.ASCII.GetBytes(resp);
                        sock.SendTo(bytes, ep);
                    }
                }
                await Task.Delay(80, ct);
            }
            catch (OperationCanceledException) { break; }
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
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (sock.Available > 0)
                {
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n = sock.ReceiveFrom(buf, ref ep);
                    if (n > 12 && (buf[2] & 0x80) == 0)
                    {
                        var text = Encoding.ASCII.GetString(buf, 12, n - 12);
                        if (text.Contains("googlecast", StringComparison.OrdinalIgnoreCase) ||
                            text.Contains("_services", StringComparison.OrdinalIgnoreCase))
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

    void SendCastAnnounceLocked(uint ttl)
    {
        if (_mdnsSock is null || !IPAddress.TryParse(_lanIp, out var ip)) return;
        try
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
            WriteRRecordHeader(ms, 12, ttl, out var sdLenPos);
            long sdStart = ms.Position;
            WriteName(ms, serviceType);
            PatchLen(ms, sdLenPos, (ushort)(ms.Position - sdStart));

            WriteName(ms, serviceType);
            WriteRRecordHeader(ms, 12, ttl, out var ptrLenPos);
            long ptrStart = ms.Position;
            WriteName(ms, instance);
            PatchLen(ms, ptrLenPos, (ushort)(ms.Position - ptrStart));

            WriteName(ms, instance);
            WriteRRecordHeader(ms, 33, ttl, out var srvLenPos);
            long srvStart = ms.Position;
            Span<byte> srvPrefix = stackalloc byte[6];
            BinaryPrimitives.WriteUInt16BigEndian(srvPrefix[4..6], (ushort)_tlsPort);
            ms.Write(srvPrefix);
            WriteName(ms, host);
            PatchLen(ms, srvLenPos, (ushort)(ms.Position - srvStart));

            WriteName(ms, instance);
            WriteRRecordHeader(ms, 16, ttl, out var txtLenPos);
            long txtStart = ms.Position;
            foreach (var kv in new[]
            {
                $"id={_deviceId}",
                $"cd={_deviceId}",
                "ve=05",
                "md=AiroSharePlay Cast",
                $"fn={_deviceName}",
                "ca=4101",
                $"st={(string.IsNullOrEmpty(_activeSender) ? "0" : "1")}",
                "nf=1",
                "rs=",
            })
            {
                var b = Encoding.UTF8.GetBytes(kv);
                int len = Math.Min(255, b.Length);
                ms.WriteByte((byte)len);
                ms.Write(b, 0, len);
            }
            PatchLen(ms, txtLenPos, (ushort)(ms.Position - txtStart));

            WriteName(ms, host);
            WriteRRecordHeader(ms, 1, ttl, out var aLenPos);
            ms.Write(ip.GetAddressBytes());
            PatchLen(ms, aLenPos, 4);

            var pkt = ms.ToArray();
            var targets = LanNetworkHelper.GetLanAddresses().Select(a => a.Address).Distinct().ToList();
            if (targets.Count == 0) targets.Add(ip);
            foreach (var addr in targets)
            {
                try
                {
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

    static void WriteRRecordHeader(Stream s, ushort type, uint ttl, out long lenPos)
    {
        Span<byte> meta = stackalloc byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(meta[0..2], type);
        BinaryPrimitives.WriteUInt16BigEndian(meta[2..4], 0x0001);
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
        try { _cts?.Cancel(); } catch { }
        try { _tlsListener?.Stop(); } catch { }
        try { _httpListener?.Stop(); } catch { }
        try { _mdnsSock?.Close(); } catch { }
        try { _ssdpSock?.Close(); } catch { }
        foreach (var c in _clients.ToList()) { try { c.Dispose(); } catch { } }
        _clients.Clear();
        _cts = null;
        _tlsListener = null;
        _httpListener = null;
        _mdnsSock = null;
        _ssdpSock = null;
        _configKey = "";
        _activeSender = "";
        _activeSessionId = "";
        _activeMediaUrl = "";
        _lastWebFrameDataUrl = "";
        _uploadedMediaBytes = null;
        _playerState = "IDLE";
        if (wasRunning) SessionEnded?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate) StopLocked();
        _rsaKey?.Dispose();
        _cert?.Dispose();
    }
}
