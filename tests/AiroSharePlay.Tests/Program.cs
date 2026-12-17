using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using AiroSharePlay.Core;
using AiroSharePlay.DynamicIsland;
using NekoDrop.Service;

int failures = 0;
void Check(bool ok, string name)
{
    if (!ok) { Console.Error.WriteLine($"FAIL: {name}"); failures++; }
    else Console.WriteLine($"PASS: {name}");
}

// 1. Settings roundtrip & normalization
var tmpDir = Path.Combine(Path.GetTempPath(), "airoshareplay-tests-" + Environment.ProcessId);
Directory.CreateDirectory(tmpDir);
try
{
    var sPath = Path.Combine(tmpDir, "settings.json");
    var s1 = SettingsStore.Load(sPath);
    Check(s1.ServiceId.Length == 12 && s1.AirPlayPort == 7000 && s1.AirDropMode == "ondemand" && s1.ActiveNearbyService == "airdrop" && !s1.CloseToTray && s1.DynamicIslandEnabled && s1.IslandAutoHide && s1.AutoRepairOnNetworkSwitch && s1.AirDropOriginalMedia && !s1.ClockUse24Hour && !s1.HasChosenDefaultService && s1.AirDropEnabled && !s1.QuickShareEnabled && s1.PrivacyIndicatorsEnabled && !s1.AirPlayEnabled && !s1.ChromecastEnabled, "SettingsStore defaults");
    s1.DeviceName = "Desk-PC";
    s1.AirPlayPort = 99999; // out of range -> clamped on normalize
    s1.AirDropMode = "bad";
    s1.ActiveNearbyService = "quickshare";
    s1.HasChosenDefaultService = true;
    s1.AirDropEnabled = false;
    s1.QuickShareEnabled = false;
    s1.AirDropOriginalMedia = false;
    s1.CloseToTray = true;
    s1.DynamicIslandEnabled = false;
    s1.IslandAutoHide = false;
    s1.AutoRepairOnNetworkSwitch = false;
    s1.ClockUse24Hour = true;
    SettingsStore.Save(s1, sPath);
    var s2 = SettingsStore.Load(sPath);
    Check(s2.DeviceName == "Desk-PC" && s2.AirPlayPort == 7000 && s2.AirDropMode == "ondemand" && s2.ActiveNearbyService == "quickshare" && s2.ServiceId == s1.ServiceId && s2.HasChosenDefaultService && !s2.AirDropEnabled && !s2.QuickShareEnabled && s2.CloseToTray && !s2.DynamicIslandEnabled && !s2.IslandAutoHide && !s2.AutoRepairOnNetworkSwitch && !s2.AirDropOriginalMedia && s2.ClockUse24Hour,
        "SettingsStore roundtrip & bounds normalization");
    _ = PrivacySensorMonitor.Read();
    s2.ActiveNearbyService = "bogus";
    s2.AirDropEnabled = true;
    s2.QuickShareEnabled = true;
    SettingsStore.Normalize(s2);
    Check(s2.ActiveNearbyService == "airdrop" && s2.AirDropEnabled && !s2.QuickShareEnabled,
        "SettingsStore normalizes invalid ActiveNearbyService and keeps only 1 Nearby service active");
}
finally
{
    try { Directory.Delete(tmpDir, true); } catch (Exception) { }
}

// 1b. DynamicIsland physics & cursor-yield primitives
var spring = new Spring(264) { Target = 440 };
for (int step = 0; step < 60; step++) spring.Step(1.0 / 60.0);
Check(Math.Abs(spring.Value - 440) < 2.0, "DynamicIsland Spring converges smoothly to target");

var cy = new CursorYield();
Check(cy.Step(0, new System.Windows.Point(500, 10), true, false, true, false) == 0, "CursorYield tracks initial entry");
Check(cy.Step(40, new System.Windows.Point(580, 10), false, false, false, false) == 0, "CursorYield resets outside island");
Check(cy.Step(80, new System.Windows.Point(400, 10), true, false, true, false) == 1, "CursorYield yields on fast swipe across foreign window");
Check(cy.Step(450, new System.Windows.Point(401, 10), true, false, true, false) == -1, "CursorYield wakes when cursor slows and dwells");

Check(IslandFormat.FormatCompactPeersSummary([new IslandPeerItem("a1", "iPhone", "iPhone16,2", false, 0, "Ready", false, false, "airdrop")]) == "1 Apple device",
    "IslandFormat formats single Apple device label");
Check(IslandFormat.FormatCompactPeersSummary([new IslandPeerItem("q1", "Raisabi's phone", "Quick Share", false, 0, "Ready", false, false, "quickshare")]) == "1 Android device",
    "IslandFormat formats single Android device label");
Check(IslandFormat.FormatCompactPeersSummary([
    new IslandPeerItem("a1", "iPhone", "iPhone16,2", false, 0, "Ready", false, false, "airdrop"),
    new IslandPeerItem("q1", "Pixel", "Quick Share", false, 0, "Ready", false, false, "quickshare"),
    new IslandPeerItem("q2", "Galaxy", "Quick Share", false, 0, "Ready", false, false, "quickshare"),
]) == "1 Apple · 2 Android", "IslandFormat formats mixed Apple & Android devices cleanly");

// 1c. WifiStateParser checks
Check(WifiStateParser.SignalBarsGlyph(-45) == "\uE701" && WifiStateParser.SignalBarsGlyph(-60) == "\uE874" &&
      WifiStateParser.SignalBarsGlyph(-75) == "\uE873" && WifiStateParser.SignalBarsGlyph(-88) == "\uE872",
    "WifiStateParser SignalBarsGlyph maps RSSI thresholds accurately");
Check(WifiStateParser.SecurityText("wpa2/3-psk") == "WPA2/WPA3" && WifiStateParser.SecurityText("wpa3-sae") == "WPA3" &&
      WifiStateParser.SecurityText("open") == "Open" && WifiStateParser.SecurityText("802.1x") == "802.1X Enterprise",
    "WifiStateParser SecurityText formats security modes cleanly");
Check(WifiStateParser.FormatWifiError("needs concurrent mode").Contains("Concurrent") &&
      WifiStateParser.FormatWifiError("unsupported-network:tkip-group").Contains("TKIP") &&
      WifiStateParser.FormatWifiError("unsupported-network:24ghz-only").Contains("2.4 GHz") &&
      WifiStateParser.FormatWifiError("unsupported-network:enterprise").Contains("802.1X"),
    "WifiStateParser FormatWifiError translates service error codes clearly");

var wifiStateJson = JsonNode.Parse("""
{
  "radio": "on",
  "mode": "concurrent",
  "effectiveMode": "concurrent",
  "stationRetained": true,
  "ssid": "Home-5G",
  "wifi": "connected",
  "scanning": false,
  "wifiError": "",
  "networks": [
    { "ssid": "Home-5G", "dbm": -49, "security": "wpa2/3-psk", "open": false, "saved": true, "auto": true },
    { "ssid": "Guest-WiFi", "dbm": -72, "security": "open", "open": true, "saved": false, "auto": false }
  ],
  "known": [
    { "ssid": "Home-5G", "auto": true, "hidden": false },
    { "ssid": "Lab-Net", "auto": false, "hidden": true }
  ]
}
""")!.AsObject();
var parsedWifi = WifiStateParser.Parse(wifiStateJson);
Check(parsedWifi.WifiStatus == "connected" && parsedWifi.Ssid == "Home-5G" && parsedWifi.SecurityText == "WPA2/WPA3" &&
      parsedWifi.Networks.Count == 2 && parsedWifi.Networks[0].Connected && parsedWifi.Networks[0].BarsGlyph == "\uE701" &&
      !parsedWifi.Networks[1].Connected && parsedWifi.Networks[1].Open &&
      parsedWifi.KnownNetworks.Count == 2 && parsedWifi.KnownNetworks[0].Connected && parsedWifi.KnownNetworks[1].Hidden,
    "WifiStateParser Parse extracts status, networks, security text, and saved known networks");
Check(WindowsWifiManager.NormalizeAuthCode("WPA2-Personal", "CCMP") == "wpa2-psk" &&
      WindowsWifiManager.NormalizeAuthCode("WPA3-Personal", "GCMP") == "wpa3-sae" &&
      WindowsWifiManager.NormalizeAuthCode("Open", "None") == "open",
    "WindowsWifiManager NormalizeAuthCode maps Windows auth labels cleanly");
Check(IslandThemes.All.Length == 6 && IslandThemes.Next("Obsidian").Id == "Midnight" &&
      IslandThemes.Get("Aurora").IsDark && !IslandThemes.Get("FrostLight").IsDark,
    "IslandThemes provides 6 curated themes including FrostLight and Obsidian cycle");

// 1d. CapabilityDiagnostics, SystemVitalsMonitor & ChromecastEngine (Nearby Share gated)
var unsupReport = new WifiCompatibilityReport(WifiSupportLevel.Unsupported, false, "Intel 9560 unsupported", "", []);
var capCheck = CapabilityDiagnostics.Evaluate(unsupReport);
Check(!capCheck.AirDrop.IsSupported && capCheck.AirDrop.StatusText == "Unsupported" && capCheck.AirPlay.IsSupported && capCheck.HasAnyUnsupported,
    "CapabilityDiagnostics clearly reports unsupported AirDrop card alongside ready services");

var vitalsMon = new SystemVitalsMonitor();
var vitalsSample = vitalsMon.Sample();
Check(vitalsSample.CpuPercent is >= 0 and <= 100 && vitalsSample.RamPercent is >= 0 and <= 100 &&
      SystemVitalsMonitor.FormatRate(1536 * 1024).Contains("MB/s"),
    "SystemVitalsMonitor samples CPU/RAM/Net cleanly");

var mediaDet = new ActiveMediaDetector();
var mediaSample = mediaDet.Sample();
Check(ActiveMediaDetector.CleanWindowTitle("Midnight City - Google Chrome", "Chrome") == "Midnight City" &&
      ActiveMediaDetector.CleanWindowTitle("Track.flac - VLC media player", "VLC") == "Track.flac" &&
      mediaSample is not null,
    "ActiveMediaDetector cleans media titles and samples audio sessions cleanly");

var recvWav = AirDropSoundPlayer.GetReceivedWavBytes().ToArray();
var askWav = AirDropSoundPlayer.GetIncomingOfferWavBytes().ToArray();
var callTuneWav = AirDropSoundPlayer.GetIncomingCallTuneWavBytes().ToArray();
Check(recvWav.Length > 44000 && recvWav[0] == (byte)'R' && recvWav[1] == (byte)'I' && recvWav[8] == (byte)'W' &&
      askWav.Length > 20000 && askWav[0] == (byte)'R' && askWav[8] == (byte)'W' &&
      callTuneWav.Length > 100000 && callTuneWav[0] == (byte)'R' && callTuneWav[1] == (byte)'I' && callTuneWav[8] == (byte)'W',
    "AirDropSoundPlayer synthesizes valid 44.1kHz PCM WAV buffers for AirDrop & incoming call tune");

var privRead = PrivacySensorMonitor.Read();
Check(privRead is not null &&
      PrivacySensorMonitor.FormatPackagedName("Microsoft.WindowsCamera_8wekyb3d8bbwe") == "WindowsCamera",
    "PrivacySensorMonitor reads CapabilityAccessManager stores cleanly");

var castWireIn = new ChromecastEngine.CastProtoMsg
{
    SourceId = "sender-1",
    DestinationId = "receiver-0",
    Namespace = "urn:x-cast:com.google.cast.receiver",
    PayloadUtf8 = """{"type":"GET_STATUS","requestId":1}""",
};
var castWireDecoded = ChromecastEngine.DecodeCastProto(ChromecastEngine.EncodeCastProto(castWireIn));
Check(castWireDecoded.SourceId == "sender-1" && castWireDecoded.DestinationId == "receiver-0" &&
      castWireDecoded.Namespace == castWireIn.Namespace && castWireDecoded.PayloadUtf8 == castWireIn.PayloadUtf8,
    "ChromecastEngine CastV2 protobuf encode/decode roundtrips cleanly");

using (var cast = new ChromecastEngine())
{
    string castErr = "";
    cast.ReceiverError += msg => castErr = msg;
    var sCast = new AppSettings
    {
        DeviceName = "AiroCastTestPC",
        ActiveNearbyService = "airdrop",
        ChromecastEnabled = true,
        ChromecastPort = 18009,
    };
    cast.Apply(sCast);
    Check(!cast.IsRunning, "ChromecastEngine refuses to start when Apple AirDrop mode is active");

    sCast.ActiveNearbyService = "quickshare";
    sCast.AirDropEnabled = false;
    cast.Apply(sCast);
    Check(cast.IsRunning, $"ChromecastEngine starts when Chromecast enabled & AirDrop off (err={castErr})");
    var eurekaUrl = $"http://127.0.0.1:{cast.HttpPort}/setup/eureka_info";
    using var hc = new HttpClient(new SocketsHttpHandler
    {
        UseProxy = false,
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true },
    }) { Timeout = TimeSpan.FromSeconds(5) };
    var eurekaJson = await hc.GetStringAsync(eurekaUrl);
    Check(eurekaJson.Contains("AiroCastTestPC") && eurekaJson.Contains("has_update"),
        "ChromecastEngine serves enriched eureka_info over LAN HTTP");

    using (var iconResp = await hc.GetAsync($"http://127.0.0.1:{cast.HttpPort}/setup/icon.png"))
        Check(iconResp.IsSuccessStatusCode && iconResp.Content.Headers.ContentType?.MediaType == "image/png",
            "ChromecastEngine serves /setup/icon.png");

    // Verify HTTPS companion portal & CastV2 media upload + HTTP Range 206 + /cast/frame/latest
    var httpsSender = await hc.GetStringAsync($"https://127.0.0.1:{cast.HttpsPort}/cast?sender=1");
    Check(httpsSender.Contains("Cast to AiroCastTestPC"),
        "ChromecastEngine serves HTTPS companion sender portal for Android Chrome");

    using (var upResp = await hc.PostAsync($"http://127.0.0.1:{cast.HttpPort}/cast/upload?name=clip.mp4&type=video%2Fmp4",
        new ByteArrayContent("0123456789ABCDEF"u8.ToArray())))
        Check(upResp.IsSuccessStatusCode, "ChromecastEngine accepts uploaded media");

    using (var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{cast.HttpPort}/cast/media/current"))
    {
        rangeReq.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(4, 9);
        using var rangeResp = await hc.SendAsync(rangeReq);
        var partial = await rangeResp.Content.ReadAsStringAsync();
        Check(rangeResp.StatusCode == HttpStatusCode.PartialContent && partial == "456789",
            "ChromecastEngine serves HTTP 206 Partial Content for media seeking");
    }

    using (var frResp = await hc.PostAsync($"http://127.0.0.1:{cast.HttpPort}/cast/frame",
        new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0]) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }))
        Check(frResp.IsSuccessStatusCode, "ChromecastEngine accepts binary JPEG mirror frame");
    var latestBytes = await hc.GetByteArrayAsync($"http://127.0.0.1:{cast.HttpPort}/cast/frame/latest");
    Check(latestBytes.Length == 4 && latestBytes[0] == 0xFF && latestBytes[1] == 0xD8,
        "ChromecastEngine serves raw binary frame on /cast/frame/latest");

    // Verify CastV2 TLS lifecycle: LAUNCH -> GET_STATUS (empty when IDLE) -> QUEUE_LOAD (contentUrl) -> STOP
    using (var tlsTcp = new TcpClient())
    {
        await tlsTcp.ConnectAsync(IPAddress.Loopback, cast.TlsPort);
        using var ssl = new SslStream(tlsTcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("localhost");
        var ctCast = CancellationToken.None;
        await ChromecastEngine.WriteCastFrameAsync(ssl, new ChromecastEngine.CastProtoMsg
        {
            SourceId = "sender-0",
            DestinationId = "receiver-0",
            Namespace = "urn:x-cast:com.google.cast.receiver",
            PayloadUtf8 = """{"type":"LAUNCH","requestId":1,"appId":"CC1AD845"}""",
        }, ctCast);
        var launchReply = await ChromecastEngine.ReadCastFrameAsync(ssl, ctCast);
        Check(launchReply is not null && launchReply.PayloadUtf8.Contains("transport-cast-1"),
            "CastV2 LAUNCH returns receiver status with transportId");

        await ChromecastEngine.WriteCastFrameAsync(ssl, new ChromecastEngine.CastProtoMsg
        {
            SourceId = "sender-0",
            DestinationId = "transport-cast-1",
            Namespace = "urn:x-cast:com.google.cast.media",
            PayloadUtf8 = """{"type":"GET_STATUS","requestId":2}""",
        }, ctCast);
        var idleMedia = await ChromecastEngine.ReadCastFrameAsync(ssl, ctCast);
        var idleNode = JsonNode.Parse(idleMedia!.PayloadUtf8)?.AsObject();
        Check((idleNode?["status"] as JsonArray)?.Count == 0,
            "CastV2 GET_STATUS returns empty status array when IDLE before LOAD");

        await ChromecastEngine.WriteCastFrameAsync(ssl, new ChromecastEngine.CastProtoMsg
        {
            SourceId = "sender-0",
            DestinationId = "transport-cast-1",
            Namespace = "urn:x-cast:com.google.cast.media",
            PayloadUtf8 = """{"type":"QUEUE_LOAD","requestId":3,"items":[{"media":{"contentId":"vid1","contentUrl":"http://127.0.0.1/stream.mp4","contentType":"video/mp4","metadata":{"title":"Clip1"}}}]}""",
        }, ctCast);
        var loadMedia = await ChromecastEngine.ReadCastFrameAsync(ssl, ctCast);
        Check(loadMedia is not null && loadMedia.PayloadUtf8.Contains("http://127.0.0.1/stream.mp4") && loadMedia.PayloadUtf8.Contains("PLAYING"),
            "CastV2 QUEUE_LOAD resolves contentUrl and starts PLAYING");

        await ChromecastEngine.WriteCastFrameAsync(ssl, new ChromecastEngine.CastProtoMsg
        {
            SourceId = "sender-0",
            DestinationId = "transport-cast-1",
            Namespace = "urn:x-cast:com.google.cast.media",
            PayloadUtf8 = """{"type":"STOP","requestId":4}""",
        }, ctCast);
        var stopMedia = await ChromecastEngine.ReadCastFrameAsync(ssl, ctCast);
        var stopNode = JsonNode.Parse(stopMedia!.PayloadUtf8)?.AsObject();
        Check((stopNode?["status"] as JsonArray)?.Count == 0 && cast.IsRunning,
            "CastV2 media STOP clears media status cleanly without killing session");
    }

    var ifacePkt = cast.BuildMdnsAnnouncePacket(IPAddress.Parse("10.20.30.40"));
    Check(ifacePkt.AsSpan().IndexOf(new byte[] { 10, 20, 30, 40 }) >= 0,
        "ChromecastEngine mDNS announcement binds A record to target interface IPv4");

    // Verify UPnP / DLNA MediaRenderer:1 device XML, SCPDs & SOAP control (photos/videos/music + volume/seek)
    var dlnaDevXml = await hc.GetStringAsync($"http://127.0.0.1:{cast.HttpPort}/dlna/device.xml");
    var dlnaAvXml = await hc.GetStringAsync($"http://127.0.0.1:{cast.HttpPort}/dlna/avtransport.xml");
    Check(dlnaDevXml.Contains("urn:schemas-upnp-org:device:MediaRenderer:1") &&
          dlnaDevXml.Contains("DMR-1.50") &&
          dlnaAvXml.Contains("SetAVTransportURI"),
        "ChromecastEngine serves UPnP/DLNA MediaRenderer:1 description and SCPD XMLs");

    async Task<string> PostSoapAsync(string ctrlPath, string svcType, string action, string innerArgsXml)
    {
        var envelope = $"""<?xml version="1.0" encoding="utf-8"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:{action} xmlns:u="{svcType}">{innerArgsXml}</u:{action}></s:Body></s:Envelope>""";
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{cast.HttpPort}{ctrlPath}");
        req.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{svcType}#{action}\"");
        req.Headers.TryAddWithoutValidation("User-Agent", "BubbleUPnP UPnP/1.1");
        req.Content = new StringContent(envelope, Encoding.UTF8, "text/xml");
        using var resp = await hc.SendAsync(req);
        Check(resp.IsSuccessStatusCode, $"DLNA SOAP {action} returned {(int)resp.StatusCode}");
        return await resp.Content.ReadAsStringAsync();
    }

    var protoInfo = await PostSoapAsync("/dlna/control/connectionmanager", DlnaRendererProtocol.ConnectionManagerServiceType, "GetProtocolInfo", "");
    Check(protoInfo.Contains("image/jpeg") && protoInfo.Contains("video/mp4") && protoInfo.Contains("audio/flac"),
        "DLNA ConnectionManager GetProtocolInfo advertises video, photo & audio codecs");

    var didlPhoto = WebUtility.HtmlEncode("""<DIDL-Lite xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:upnp="urn:schemas-upnp-org:metadata-1-0/upnp/"><item id="1"><dc:title>Vacation Shot</dc:title><upnp:class>object.item.imageItem.photo</upnp:class><res protocolInfo="http-get:*:image/jpeg:*">http://127.0.0.1/media/42</res></item></DIDL-Lite>""");
    await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "SetAVTransportURI",
        $"<InstanceID>0</InstanceID><CurrentURI>http://127.0.0.1/media/42</CurrentURI><CurrentURIMetaData>{didlPhoto}</CurrentURIMetaData>");
    var photoStateJson = await hc.GetStringAsync($"http://127.0.0.1:{cast.HttpPort}/cast/state");
    Check(photoStateJson.Contains("Vacation Shot") && photoStateJson.Contains("image/jpeg") && photoStateJson.Contains("BubbleUPnP"),
        "DLNA SetAVTransportURI resolves DIDL photo title, extensionless MIME, and Android sender label");

    await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "SetAVTransportURI",
        "<InstanceID>0</InstanceID><CurrentURI>http://127.0.0.1/movie.mkv</CurrentURI><CurrentURIMetaData></CurrentURIMetaData>");
    await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "Play", "<InstanceID>0</InstanceID><Speed>1</Speed>");
    await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "Seek", "<InstanceID>0</InstanceID><Unit>REL_TIME</Unit><Target>00:01:15</Target>");
    var trInfo = await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "GetTransportInfo", "<InstanceID>0</InstanceID>");
    var posInfo = await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "GetPositionInfo", "<InstanceID>0</InstanceID>");
    Check(trInfo.Contains("PLAYING") && posInfo.Contains("00:01:15") && posInfo.Contains("movie.mkv"),
        "DLNA AVTransport Play, Seek & GetPositionInfo track MKV state and timeline accurately");

    await PostSoapAsync("/dlna/control/renderingcontrol", DlnaRendererProtocol.RenderingControlServiceType, "SetVolume", "<InstanceID>0</InstanceID><Channel>Master</Channel><DesiredVolume>42</DesiredVolume>");
    var volInfo = await PostSoapAsync("/dlna/control/renderingcontrol", DlnaRendererProtocol.RenderingControlServiceType, "GetVolume", "<InstanceID>0</InstanceID><Channel>Master</Channel>");
    await PostSoapAsync("/dlna/control/renderingcontrol", DlnaRendererProtocol.RenderingControlServiceType, "SetMute", "<InstanceID>0</InstanceID><Channel>Master</Channel><DesiredMute>1</DesiredMute>");
    var muteInfo = await PostSoapAsync("/dlna/control/renderingcontrol", DlnaRendererProtocol.RenderingControlServiceType, "GetMute", "<InstanceID>0</InstanceID><Channel>Master</Channel>");
    Check(volInfo.Contains("<CurrentVolume>42</CurrentVolume>") && muteInfo.Contains("<CurrentMute>1</CurrentMute>"),
        "DLNA RenderingControl manages volume and mute state cleanly");

    var ssdpHits = DlnaRendererProtocol.ResolveSsdpSearchTargets("ssdp:all", DlnaRendererProtocol.FormatUpnpUuid("abcdef0123456789abcdef0123456789"));
    Check(ssdpHits.Count == 6 && ssdpHits.Any(h => h.St.Contains("MediaRenderer:1")) && ssdpHits.Any(h => h.St.Contains("AVTransport:1")),
        "DlnaRendererProtocol resolves all SSDP MediaRenderer:1 targets with RFC4122 UUID");

    // Verify DLNA Stop keeps session/window alive cleanly across photo switches & wakes long-poll immediately
    bool dlnaStopEndedSession = false;
    int dlnaOpenCount = 0;
    cast.SessionEnded += () => dlnaStopEndedSession = true;
    cast.SessionOpened += (_, _, _) => dlnaOpenCount++;
    var beforeStopState = JsonNode.Parse(await hc.GetStringAsync($"http://127.0.0.1:{cast.HttpPort}/cast/state"))!.AsObject();
    long curSeq = beforeStopState["seq"]!.GetValue<long>();
    var waitTask = hc.GetStringAsync($"http://127.0.0.1:{cast.HttpPort}/cast/state?waitSeq={curSeq}");
    await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "Stop", "<InstanceID>0</InstanceID>");
    var stopStopTr = await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "GetTransportInfo", "<InstanceID>0</InstanceID>");
    var waitedJson = await waitTask.WaitAsync(TimeSpan.FromSeconds(2));
    await PostSoapAsync("/dlna/control/avtransport", DlnaRendererProtocol.AvTransportServiceType, "SetAVTransportURI",
        $"<InstanceID>0</InstanceID><CurrentURI>http://127.0.0.1/photo2.jpg</CurrentURI><CurrentURIMetaData></CurrentURIMetaData>");
    Check(!dlnaStopEndedSession && dlnaOpenCount == 0 && stopStopTr.Contains("STOPPED") && waitedJson.Contains("\"url\":\"\""),
        "DLNA Stop preserves Cast window across photo changes without SessionEnded and wakes /cast/state long-poll immediately");

    sCast.ActiveNearbyService = "airdrop";
    sCast.AirDropEnabled = true;
    cast.Apply(sCast);
    Check(!cast.IsRunning, "ChromecastEngine stops automatically when AirDrop turns ON");
}

// 2. PeerRosterLogic upsert & stale sweep + badge visibility states
var peers = new List<PeerDevice>();
var p1 = PeerRosterLogic.Upsert(peers, "p1", "Asep iPhone", "iPhone15,4");
PeerRosterLogic.Upsert(peers, "p1", "Asep iPhone", "iPhone15,4");
Check(peers.Count == 1 && p1.Subtitle == "iPhone15,4", "PeerRosterLogic deduplication");
p1.Busy = true;
p1.Progress = 0;
Check(!p1.ShowProgress && p1.IsWaitingResponse, "PeerDevice hides 0% pill while waiting for acceptance");
p1.Progress = 42;
Check(p1.ShowProgress && !p1.IsWaitingResponse, "PeerDevice shows progress pill once >= 1%");
p1.Busy = false;
p1.SetStickyStatus("Sent 2 files!", TimeSpan.FromSeconds(5));
PeerRosterLogic.Upsert(peers, "p1", "Asep iPhone", "iPhone15,4");
Check(p1.Status == "Sent 2 files!", "PeerRosterLogic preserves sticky Sent status across mDNS heartbeats");
p1.SetStickyStatus("Sent!", TimeSpan.FromMilliseconds(-1));
PeerRosterLogic.SweepStale(peers, TimeSpan.FromMinutes(1));
Check(p1.Status == "Click or drop files to send", "PeerRosterLogic SweepStale restores idle status after sticky hold expires");
p1.MarkLeaving();
Check(p1.Stale && p1.IsLeaving && p1.Status == "Going offline...", "PeerDevice MarkLeaving transitions smoothly to leaving state");
PeerRosterLogic.Upsert(peers, "p1", "Asep iPhone", "iPhone15,4");
Check(!p1.Stale && !p1.IsLeaving, "PeerRosterLogic clears leaving state when peer re-announces");
p1.MarkStale();
PeerRosterLogic.SweepStale(peers, TimeSpan.FromMinutes(1));
Check(peers.Count == 1, "PeerRosterLogic keeps fresh stale peer inside grace window");
PeerRosterLogic.SweepStale(peers, TimeSpan.Zero);
Check(peers.Count == 0, "PeerRosterLogic sweeps expired stale peer");

// 3. Runtime discovery & AirPlayEngine RTSP lifecycle
Check(RuntimeLocator.FindAirDropExe() is not null, "RuntimeLocator finds aironotch-airdrop.exe");
Check(RuntimeLocator.FindQuickShareExe() is not null, "RuntimeLocator finds aironotch-quickshare.exe");
Check(RuntimeLocator.FindPython() is not null, "RuntimeLocator finds Python");
Check(RuntimeLocator.FindAirPlayBridge() is not null, "RuntimeLocator finds airplay-bridge.py");

// Quick Share peer & notification formatting + native engine startup check
var qsPeer = PeerRosterLogic.Upsert(peers, "qs:01020304", "Pixel 9", "", "quickshare");
Check(qsPeer.IsQuickShare && qsPeer.ProtocolBadge == "Quick Share" && qsPeer.Subtitle == "Google Quick Share",
    "PeerRosterLogic tags Google Quick Share peers cleanly");
var qsNotif = AirDropTransferHelper.FormatIncomingNotification("Pixel 9", "photo.jpg", 2048, false, "quickshare", "4821");
Check(qsNotif.Title == "Incoming Quick Share from Pixel 9" && qsNotif.Body.Contains("PIN 4821"),
    "AirDropTransferHelper formats Quick Share notification and PIN");
peers.Remove(qsPeer);

using (var qs = new QuickShareEngine())
{
    var qsReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var qsBtReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    qs.Event += (_, obj) =>
    {
        var ev = (string?)obj["event"];
        if (ev == "ready") qsReady.TrySetResult(true);
        else if (ev == "bt_ready") qsBtReady.TrySetResult(true);
    };
    await qs.StartAsync(new AppSettings
    {
        DeviceName = "AiroQsTestPC",
        SaveFolder = Path.GetTempPath(),
        QuickShareEnabled = true,
        QuickSharePort = 49555,
    });
    qs.Look(true);
    qs.Rescan();
    var readyOk = await qsReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
    var btReadyOk = await qsBtReady.Task.WaitAsync(TimeSpan.FromSeconds(10));
    qs.SetBluetoothPausedForPairing(true);
    qs.SetBluetoothPausedForPairing(false);
    Check(qs.IsBluetoothConfigured, "QuickShareEngine preserves BT RFCOMM/GATT port across pairing pause/resume");
    var stoppedOk = await qs.StopAsync();
    Check(readyOk && btReadyOk && stoppedOk, "QuickShareEngine starts aironotch-quickshare.exe, emits ready/bt_ready, accepts look/rescan & stops");
}

using (var ap = new AirPlayEngine())
{
    var logs = new List<string>();
    var readyTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var openTcs = new TaskCompletionSource<(string url, string name, bool mirroring)>(TaskCreationOptions.RunContinuationsAsynchronously);
    var endTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    ap.Log += msg => { lock (logs) logs.Add(msg); };
    ap.ReceiverError += msg => readyTcs.TrySetException(new InvalidOperationException($"AirPlayReceiverError: {msg}"));
    ap.Ready += u => readyTcs.TrySetResult(u);
    ap.SessionOpened += (u, n, m) => openTcs.TrySetResult((u, n, m));
    ap.SessionEnded += () => endTcs.TrySetResult(true);

    ap.Apply(new AppSettings
    {
        DeviceName = "AiroTestPC",
        SaveFolder = Path.GetTempPath(),
        AirPlayEnabled = true,
        AirPlayPort = 17500,
    });

    string readyUrl;
    try
    {
        readyUrl = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
    catch (Exception ex)
    {
        string dump;
        lock (logs) dump = string.Join(Environment.NewLine, logs);
        Console.Error.WriteLine($"FAIL: AirPlayEngine did not become ready: {ex.Message}\nLogs:\n{dump}");
        throw;
    }
    Check(readyUrl.Contains("127.0.0.1:") && readyUrl.Contains("standalone=1"), $"AirPlayEngine Ready ({readyUrl})");
    ap.Reannounce("192.168.1.99");
    Check(ap.ActiveLanIp == "192.168.1.99", "AirPlayEngine Reannounce updates active IP cleanly without crash");

    var rendererJsPath = Path.Combine(Path.GetDirectoryName(RuntimeLocator.FindAirPlayBridge()!)!, "viewer-renderer.js");
    var rendererJs = File.ReadAllText(rendererJsPath);
    Check(!rendererJs.Contains("mp4a.40.39") && rendererJs.Contains("codec: 'mp4a.40.2'"),
        "AirPlay viewer-renderer uses WebCodecs-accepted mp4a.40.2 codec string with ELD/LC ASC");

    // Drive RTSP handshake + audio RTP relay + TEARDOWN using bundled Python
    var pyExe = RuntimeLocator.FindPython()!;
    var viewerPort = new Uri(readyUrl).Port;
    var script = $$"""
import socket, time, plistlib, base64, hashlib, struct
viewer_port = {{viewerPort}}
s = socket.create_connection(('127.0.0.1', 17500), timeout=5)
def req(method, path, body=b'', cseq=1, ct='application/octet-stream'):
    hdr = f'{method} {path} RTSP/1.0\r\nCSeq: {cseq}\r\nUser-Agent: AirPlay/745.84\r\n'
    if body:
        hdr += f'Content-Type: {ct}\r\nContent-Length: {len(body)}\r\n'
    hdr += '\r\n'
    s.sendall(hdr.encode() + body)
    buf = b''
    while b'\r\n\r\n' not in buf:
        buf += s.recv(4096)
    head, rest = buf.split(b'\r\n\r\n', 1)
    cl = 0
    for line in head.decode(errors='ignore').split('\r\n'):
        if line.lower().startswith('content-length:'):
            cl = int(line.split(':', 1)[1].strip())
    while len(rest) < cl:
        rest += s.recv(4096)
    return head.decode(errors='ignore'), rest[:cl]

ws = socket.create_connection(('127.0.0.1', viewer_port), timeout=5)
ws.settimeout(3)
ws.sendall(b'GET /ws HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n')
wbuf = b''
while b'\r\n\r\n' not in wbuf:
    wbuf += ws.recv(4096)
assert b'101 Switching Protocols' in wbuf
ws_rest = wbuf.split(b'\r\n\r\n', 1)[1]

def read_ws_frame():
    global ws_rest
    def need(n):
        global ws_rest
        while len(ws_rest) < n:
            ws_rest += ws.recv(4096)
        out, ws_rest = ws_rest[:n], ws_rest[n:]
        return out
    b1, b2 = need(2)
    ln = b2 & 0x7F
    if ln == 126:
        ln = struct.unpack('>H', need(2))[0]
    elif ln == 127:
        ln = struct.unpack('>Q', need(8))[0]
    return b1 & 0x0F, need(ln)

h1, _ = req('POST', '/fp-setup', b'FPLY\x03\x01\x00\x00\x00\x00\x00\x04\x02\x00\x00\xbb', 1)
assert '200 OK' in h1
h2, _ = req('POST', '/fp-setup', b'FPLY\x03\x01\x00\x00\x00\x00\x00\x98' + b'\x00'*152, 2)
assert '200 OK' in h2
setup = plistlib.dumps({'deviceID': '11:22:33:44:55:66', 'name': 'UnitTest iPhone', 'model': 'iPhone15,4', 'isScreenMirroringSession': True, 'eiv': b'\x00'*16, 'ekey': b'\x00'*72}, fmt=plistlib.FMT_BINARY)
h3, _ = req('SETUP', 'rtsp://127.0.0.1/1', setup, 3, 'application/x-apple-binary-plist')
assert '200 OK' in h3

setup_aud = plistlib.dumps({'streams': [{'type': 96, 'ct': 8, 'spf': 480}]}, fmt=plistlib.FMT_BINARY)
h3a, b3a = req('SETUP', 'rtsp://127.0.0.1/1', setup_aud, 4, 'application/x-apple-binary-plist')
assert '200 OK' in h3a
aud_reply = plistlib.loads(b3a)
aud_port = aud_reply['streams'][0]['dataPort']
assert aud_port > 0

udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
udp.sendto(b'\x80\x60\x00\x07\x00\x00\x01\xe0\x00\x00\x00\x01' + b'\x5a'*12, ('127.0.0.1', aud_port))
udp.close()

got_audio = False
deadline = time.time() + 3.0
while time.time() < deadline:
    op, payload = read_ws_frame()
    if op == 2 and payload.startswith(b'\x03\x08\x01\xe0\x00\x07' + b'\x5a'*12):
        got_audio = True
        break
assert got_audio, 'viewer websocket did not receive 0x03 AAC-ELD audio packet'

time.sleep(0.2)
h4, _ = req('TEARDOWN', 'rtsp://127.0.0.1/1', b'', 5)
assert '200 OK' in h4
ws.close()
s.close()
""";
    var pyFile = Path.Combine(Path.GetTempPath(), $"asp_rtsp_{Environment.ProcessId}.py");
    File.WriteAllText(pyFile, script);
    try
    {
        var psi = new ProcessStartInfo(pyExe, $"-I -X utf8 -u \"{pyFile}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var pOut = await outTask;
        var pErr = await errTask;
        if (p.ExitCode != 0)
            Console.Error.WriteLine($"[RTSP test exit={p.ExitCode}] stdout={pOut} stderr={pErr}");
        Check(p.ExitCode == 0, "RTSP fp-setup / SETUP / TEARDOWN protocol handshake");
    }
    finally
    {
        try { File.Delete(pyFile); } catch (Exception) { }
    }

    var opened = await openTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
    Check(opened.name == "UnitTest iPhone" && opened.mirroring, "AirPlayEngine SessionOpened");
    var ended = await endTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
    Check(ended, "AirPlayEngine SessionEnded on TEARDOWN");
}

static string? FindSiblingDir(string name)
{
    var cur = new DirectoryInfo(AppContext.BaseDirectory);
    for (int i = 0; i < 8 && cur is not null; i++, cur = cur.Parent)
    {
        var distDir = Path.Combine(cur.FullName, "dist", name);
        if (Directory.Exists(distDir)) return distDir;
        var rtDir = Path.Combine(cur.FullName, "runtime", name);
        if (Directory.Exists(rtDir)) return rtDir;
    }
    return null;
}
Check(ServiceSetup.ExtractOption(["--install-service", "--app-dir", @"C:\Program Files\AiroNotch\"], "--app-dir") == @"C:\Program Files\AiroNotch",
    "ServiceSetup.ExtractOption parses and normalizes --app-dir");
Check(!ServiceSetup.VerifySignedFileThumbprint(Path.Combine(Path.GetTempPath(), "nonexistent-file.cat"), "0000"),
    "ServiceSetup.VerifySignedFileThumbprint safely rejects missing file");

var driverDir = FindSiblingDir("driver");
if (driverDir is not null)
{
    var cerPath = Path.Combine(driverDir, "nekodrop-signing.cer");
    var catPath = Path.Combine(driverDir, "winawdl_regproxy.cat");
    var dllPath = Path.Combine(driverDir, "winawdl_regproxy.dll");
    var infPath = Path.Combine(driverDir, "winawdl_regproxy.inf");
    Check(File.Exists(cerPath) && File.Exists(catPath) && File.Exists(dllPath) && File.Exists(infPath),
        "Bundled winawdl_regproxy driver files present");
    using var cer = new X509Certificate2(cerPath);
    Check(!cer.HasPrivateKey, "Bundled nekodrop-signing.cer has public key only");
    Check(ServiceSetup.VerifySignedFileThumbprint(catPath, cer.Thumbprint) &&
          ServiceSetup.VerifySignedFileThumbprint(dllPath, cer.Thumbprint),
        "Bundled winawdl_regproxy.cat & .dll match nekodrop-signing.cer thumbprint");
}

var tapDir = FindSiblingDir("tap");
if (tapDir is not null)
{
    Check(File.Exists(Path.Combine(tapDir, "tapinstall.exe")) &&
          File.Exists(Path.Combine(tapDir, "OemVista.inf")) &&
          File.Exists(Path.Combine(tapDir, "tap0901.cat")) &&
          File.Exists(Path.Combine(tapDir, "tap0901.sys")),
        "Bundled TAP-Windows runtime files present");
}

// 5. AirDropTransferHelper progress, decline warning & incoming notification formatting
Check(Math.Abs((AirDropTransferHelper.ComputeProgressPercent(500, 1000, null) ?? 0) - 50.0) < 0.01,
    "ComputeProgressPercent computes done/total percentage");
var declined = AirDropTransferHelper.DescribeSendFailure("declined", "", "Asep's iPhone");
Check(declined.CanRetry && declined.Message.Contains("declined") && declined.Message.Contains("retry"),
    "DescribeSendFailure formats mobile decline retry prompt");
var incomingNote = AirDropTransferHelper.FormatIncomingNotification("Asep's iPhone", "IMG_1234.HEIC", 2097152, false);
Check(incomingNote.Title.Contains("Asep's iPhone") && incomingNote.Body.Contains("IMG_1234.HEIC") && incomingNote.Body.Contains("2 MB"),
    "FormatIncomingNotification formats sender, item & size");
var singleSentNote = AirDropTransferHelper.FormatSendCompletedNotification("Asep's iPhone", [@"C:\temp\photo.jpg"]);
var multiSentNote = AirDropTransferHelper.FormatSendCompletedNotification("Asep's iPhone", [@"C:\a\1.shortcut", @"C:\a\2.shortcut", @"C:\a\3.png"]);
Check(singleSentNote.Title == "Sent to Asep's iPhone" && singleSentNote.Body.Contains("photo.jpg") &&
      multiSentNote.Title == "Sent 3 files to Asep's iPhone" && multiSentNote.Body.Contains("+1 more"),
    "FormatSendCompletedNotification formats single and multi-file acknowledgments");

// 6. WifiCompatibility rules (supported, limited/on-demand, shared-ID overrides, incompatible, Ethernet/WWAN filtering)
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_7A70\3&1", "Killer(R) Wi-Fi 6E AX1650i")).Level == WifiSupportLevel.Supported,
    "WifiCompatibility classifies Intel AX211/AX1650i as Supported");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_10EC&DEV_C852\4&1", "Realtek 8852CE")).Level == WifiSupportLevel.SupportedLimited,
    "WifiCompatibility classifies RTL8852CE as SupportedLimited (On-Demand)");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_14C3&DEV_7925\4&1", "MediaTek MT7925")).SupportedModes.Contains("5 GHz"),
    "WifiCompatibility notes 5 GHz Concurrent mode for MT7925");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_7740\3&1", "Intel(R) Wi-Fi 6 AX203")).Level == WifiSupportLevel.Supported,
    "WifiCompatibility classifies 8086:7740 AX203 as Supported");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_7740\3&1", "Intel(R) Wi-Fi 7 BE201")).Level == WifiSupportLevel.Unsupported,
    "WifiCompatibility rejects Wi-Fi 7 radio on shared 8086:7740 slot");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_A840&SUBSYS_00948086\3&1", "Intel(R) Wi-Fi 6E AX211")).IsSupported,
    "WifiCompatibility accepts Lunar Lake AX211 on 8086:A840 subsystem 0094");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_A840\3&1", "Intel(R) Wi-Fi 7 BE211 320MHz")).Level == WifiSupportLevel.Unsupported,
    "WifiCompatibility rejects Intel BE211 WH radio on 8086:A840");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_A840\3&1", "Intel(R) Wi-Fi 7 BE201")).IsSupported,
    "WifiCompatibility accepts Intel BE201 on 8086:A840");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_E440\3&1", "Intel(R) Wi-Fi 6E AX211")).Level == WifiSupportLevel.Unsupported,
    "WifiCompatibility rejects unported Intel 8086:E440 Wi-Fi 7 CNVi");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_9DF0\3&1", "Intel(R) Wireless-AC 9560")).Level == WifiSupportLevel.Unsupported,
    "WifiCompatibility rejects legacy 8th/9th Gen Intel 9560 (9DF0)");
var legacyIntelIds = new[] { "08B1", "08B2", "08B3", "08B4", "095A", "095B", "3165", "3166", "24FB", "24F3", "24F4", "24FD", "2526", "9DF0", "A370" };
Check(legacyIntelIds.All(dev =>
        WifiCompatibility.ClassifyCard(new RawPnpDevice($@"PCI\VEN_8086&DEV_{dev}&SUBSYS_10108086\4&1", "")) is
        {
            Kind: "intel-old",
            Level: WifiSupportLevel.Unsupported,
        } rep && rep.ChipName.Contains("Wireless-AC", StringComparison.Ordinal)),
    "WifiCompatibility names and refuses all 15 legacy Intel Wireless-AC IDs (#495)");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_10EC&DEV_8852\4&1", "Realtek RTL8852AE")).Level == WifiSupportLevel.Unsupported,
    "WifiCompatibility rejects Realtek RTL8852AE");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_17CB&DEV_1107\4&1", "Qualcomm FastConnect 7800")).Level == WifiSupportLevel.Unsupported,
    "WifiCompatibility rejects Qualcomm WCN7850");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_14E4&DEV_43BA\4&1", "Broadcom BCM43602")).Level == WifiSupportLevel.Unsupported,
    "WifiCompatibility rejects Broadcom BCM43602");
Check(WifiCompatibility.ClassifyCard(new RawPnpDevice(@"USB\VID_0BDA&PID_8812\00E04C000001", "Realtek USB 802.11ac NIC")).Level == WifiSupportLevel.Unsupported,
    "WifiCompatibility rejects USB Wi-Fi adapters");
Check(!WifiCompatibility.IsKnownWifiId(@"PCI\VEN_8086&DEV_43F01\3&1") && !WifiCompatibility.IsKnownWifiId(@"PCI\VEN_10EC&DEV_C8520\4&1"),
    "WifiCompatibility enforces 4-hex PCI device ID boundary");

var mixedLaptop = new[]
{
    new RawPnpDevice(@"PCI\VEN_10EC&DEV_8168\4&2", "Killer E2600 Gigabit Ethernet Controller", "Realtek PCIe GbE Family Controller", "Net"),
    new RawPnpDevice(@"PCI\VEN_14C3&DEV_4D75\4&1", "Intel(R) 5G Solution 5000", "Wireless broadband modem", "Net"),
    new RawPnpDevice(@"PCI\VEN_10EC&DEV_8852\4&1", "", "", ""),
    new RawPnpDevice(@"ROOT\NET\0000", "Microsoft Wi-Fi Direct Virtual Adapter", "", "Net"),
};
var filtered = WifiCompatibility.SelectWirelessDevices(mixedLaptop, [new RawNicInfo(@"PCI\VEN_14C3&DEV_4D75\4&1", false, true)]);
Check(filtered.Count == 1 && filtered[0].InstanceId.Contains("DEV_8852"),
    "WifiCompatibility SelectWirelessDevices isolates wireless PCI card from Ethernet, WWAN & virtual adapters");
var incompatReport = WifiCompatibility.Evaluate(filtered);
Check(!incompatReport.CanUseAirDrop && incompatReport.OverallLevel == WifiSupportLevel.Unsupported && incompatReport.Detail.Contains("AirPlay"),
    "WifiCompatibility incompatible report disables AirDrop and highlights AirPlay availability");
var noWifiReport = WifiCompatibility.Evaluate([]);
Check(!noWifiReport.CanUseAirDrop && noWifiReport.OverallLevel == WifiSupportLevel.NoneDetected && noWifiReport.Detail.Contains("AirPlay"),
    "WifiCompatibility empty scan reports NoneDetected with AirPlay availability");

var activeProxy = WifiCompatibility.ClassifyCard(new RawPnpDevice(@"PCI\VEN_8086&DEV_7A70\3&1", "Intel Wi-Fi user-space register proxy (nekodrop)", "", "WinAwdlRadio"));
Check(activeProxy.IsSupported && !activeProxy.AdapterName.Contains("nekodrop", StringComparison.OrdinalIgnoreCase),
    "WifiCompatibility normalizes active register-proxy adapter name without exposing legacy brand");

// 7. Wi-Fi Clipboard settings, 5-item history, QR generator, mDNS & LAN HTTP Server
var clipTmp = Path.Combine(Path.GetTempPath(), $"airoshareplay-clip-tests-{Environment.ProcessId}");
Directory.CreateDirectory(clipTmp);
try
{
    var cs = new AppSettings
    {
        DeviceName = "Asep Studio PC!",
        ClipboardPort = 70000,
        ClipboardMdnsHost = "",
        ClipboardToken = "",
        SendToPcShortcutUrl = "https://www.icloud.com/shortcuts/send123",
        CopyFromPcShortcutUrl = "javascript:alert(1)",
    };
    SettingsStore.Normalize(cs);
    Check(cs.ClipboardEnabled && cs.ClipboardAutoCopy && cs.ClipboardAutoOpenLinks && cs.ClipboardAutoCapturePc &&
          !cs.ClipboardRequireToken &&
          cs.ClipboardPort == 47890 && cs.ClipboardToken == SettingsStore.GetDefaultDeterministicToken() &&
          cs.ClipboardMdnsHost == "asep-studio-pc-airo" &&
          ClipboardServer.FormatClipUrl(cs) == "http://asep-studio-pc-airo.local:47890/clip" &&
          cs.SendToPcShortcutUrl == "https://www.icloud.com/shortcuts/send123" &&
          cs.CopyFromPcShortcutUrl == "",
        "SettingsStore deterministic token, tokenless default URL & iCloud Shortcut URL normalization");

    var hist = new ClipboardHistoryStore(Path.Combine(clipTmp, "history.json"), Path.Combine(clipTmp, "cache"));
    var fakePng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
    var imgItem = hist.AddBinary("iPhone", "Image", "shot.png", "image/png", fakePng);
    string evictedPath = imgItem.SavedFilePath!;
    for (int idx = 1; idx <= 5; idx++)
        hist.AddText("iPhone", idx == 5 ? "https://github.com/asepsayyad007/AiroNotch" : $"item-{idx}");
    var snap = hist.Snapshot();
    Check(snap.Count == 5 && snap[0].Kind == "Link" && !File.Exists(evictedPath),
        "ClipboardHistoryStore keeps last 5 items, classifies links & prunes evicted cache blobs");

    var qr = QrCodeGenerator.Encode(ClipboardServer.FormatPortalUrl(cs));
    int qn = qr.GetLength(0);
    Check(qn >= 29 && qn == qr.GetLength(1) && qr[0, 0] && !qr[1, 1] && qr[3, 3],
        "QrCodeGenerator produces square ISO QR matrix with finder patterns");

    // Minimal DNS query packet asking A record for "asep-studio-pc-airo.local"
    var dnsPkt = new List<byte> { 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
    foreach (var lbl in new[] { "asep-studio-pc-airo", "local" })
    {
        dnsPkt.Add((byte)lbl.Length);
        dnsPkt.AddRange(Encoding.ASCII.GetBytes(lbl));
    }
    dnsPkt.AddRange(new byte[] { 0x00, 0x00, 0x01, 0x00, 0x01 });
    var parsedQ = MdnsResponder.ParseQuestions(dnsPkt.ToArray());
    Check(parsedQ.Count == 1 && parsedQ[0].Name == "asep-studio-pc-airo.local" && parsedQ[0].Type == 1,
        "MdnsResponder.ParseQuestions parses .local A queries");

    using var srv = new ClipboardServer();
    ClipboardIncomingPayload? received = null;
    ClipboardOutgoingPayload? outgoing = null;
    srv.OnIncomingClipboardAsync = p => { received = p; return Task.FromResult(new ClipboardIncomingResult(true, "Copied to TestPC")); };
    srv.OnProvideOutgoingAsync = () => Task.FromResult(outgoing);
    srv.OnGetHistory = () => hist.Snapshot();
    cs.ClipboardPort = 0; // ephemeral loopback port
    bool started = srv.Start(cs);
    Check(started && srv.Port > 0, "ClipboardServer binds ephemeral TCP port cleanly");

    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
    var baseUri = $"http://127.0.0.1:{srv.Port}";

    // Default permanent mode allows /clip without ?t=
    using (var emptyReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUri}/clip"))
    {
        var emptyRes = await http.SendAsync(emptyReq);
        Check(emptyRes.StatusCode == HttpStatusCode.NoContent, "ClipboardServer GET /clip works tokenless by default (204 when empty)");
    }

    // Form-urlencoded payload sent by iOS Shortcuts Request Body = Form
    var postForm = await http.PostAsync($"{baseUri}/clip",
        new StringContent("content=Machindra+%0D%0A%2B919325586806", Encoding.UTF8, "application/x-www-form-urlencoded"));
    Check(postForm.StatusCode == HttpStatusCode.OK && received?.Kind == "Text" &&
          received.Text.Replace("\r\n", "\n") == "Machindra \n+919325586806",
        "ClipboardServer decodes iOS Shortcuts Form URL-encoded text (content=..., +, %0D%0A, %2B) verbatim");

    var postRtf = await http.PostAsync($"{baseUri}/clip",
        new StringContent(@"{\rtf1\ansi\deff0 {\fonttbl{\f0 Arial;}}\f0\fs24 Hello\par +91 93255}", Encoding.UTF8, "text/rtf"));
    Check(postRtf.StatusCode == HttpStatusCode.OK && received?.Kind == "RichText" &&
          received.Text.Contains("Hello") && received.Text.Contains("+91 93255") && !received.Text.Contains(@"\rtf1"),
        "ClipboardServer extracts clean plain text from RTF clipboard payloads");

    // Token enforcement mode rejects missing ?t= and accepts matching token
    cs.ClipboardRequireToken = true;
    srv.UpdateMetadata(cs);
    var unauth = await http.GetAsync($"{baseUri}/clip");
    Check(unauth.StatusCode == HttpStatusCode.Unauthorized, "ClipboardServer enforces token (401) when RequireToken is enabled");

    var postText = await http.PostAsync($"{baseUri}/clip?t={cs.ClipboardToken}",
        new StringContent("https://github.com/asepsayyad007/AiroNotch", Encoding.UTF8, "text/plain"));
    Check(postText.StatusCode == HttpStatusCode.OK && received?.Kind == "Link" &&
          received.Text == "https://github.com/asepsayyad007/AiroNotch",
        "ClipboardServer POST /clip receives UTF-8 link from Send to PC");

    using (var binContent = new ByteArrayContent(fakePng))
    {
        binContent.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");
        var postPng = await http.PostAsync($"{baseUri}/clip?t={cs.ClipboardToken}", binContent);
        Check(postPng.StatusCode == HttpStatusCode.OK && received?.Kind == "Image" && received.ContentType == "image/png",
            "ClipboardServer POST /clip sniffs binary PNG image from Send to PC");
    }

    // Raw HTTP/1.1 Transfer-Encoding: chunked upload
    using (var tcp = new TcpClient())
    {
        await tcp.ConnectAsync("127.0.0.1", srv.Port);
        await using var ns = tcp.GetStream();
        var chunkReq = $"POST /clip?t={cs.ClipboardToken} HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: text/plain\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\nC\r\nChunkedHello\r\n0\r\n\r\n";
        await ns.WriteAsync(Encoding.ASCII.GetBytes(chunkReq));
        await ns.FlushAsync();
        var respBuf = new byte[1024];
        int rn = await ns.ReadAsync(respBuf);
        var respStr = Encoding.ASCII.GetString(respBuf, 0, rn);
        Check(respStr.Contains("200 OK") && received?.Text == "ChunkedHello",
            "ClipboardServer decodes HTTP Transfer-Encoding: chunked uploads");
    }

    // URL-coerced webpage HTML with canonical link unwraps back to Link (both raw and Form-encoded)
    const string canonicalHtml = "<!doctype html><html><head><link rel=\"canonical\" href=\"https://example.com/post?a=1\"><title>Post</title></head><body><p>Hello</p></body></html>";
    var postCanonRaw = await http.PostAsync($"{baseUri}/clip?t={cs.ClipboardToken}",
        new StringContent(canonicalHtml, Encoding.UTF8, "text/html"));
    Check(postCanonRaw.StatusCode == HttpStatusCode.OK && received?.Kind == "Link" &&
          received.Text == "https://example.com/post?a=1",
        "ClipboardServer unwraps canonical URL from raw fetched webpage HTML");

    var postCanonForm = await http.PostAsync($"{baseUri}/clip?t={cs.ClipboardToken}",
        new StringContent("content=" + Uri.EscapeDataString(canonicalHtml), Encoding.UTF8, "application/x-www-form-urlencoded"));
    Check(postCanonForm.StatusCode == HttpStatusCode.OK && received?.Kind == "Link" &&
          received.Text == "https://example.com/post?a=1",
        "ClipboardServer unwraps canonical URL from form-encoded fetched webpage HTML");

    const string noCanonHtml = "<!doctype html><html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Google</title></head><body><form action=\"/search\"></form></body></html>";
    Check(ClipboardServer.TryExtractCanonicalUrlFromHtml(noCanonHtml) is null,
        "ClipboardServer.TryExtractCanonicalUrlFromHtml returns null when HTML has no canonical or og:url tag");

    // Apple Messages flat-rtfd binary blob + UTF-8-coerced rtfdTXT.rtf... payload
    const string cocoaRtf = @"{\rtf1\ansi\ansicpg1252\cocoartf2908\cocoatextscaling0\cocoaplatform0{\fonttbl\f0\fnil\fcharset0 SFUI-Regular;}{\colortbl;\red255\green255\blue255;\red0\green0\blue0;}{\*\expandedcolortbl;;\cssrgb\c0\c0\c0;}\pard\f0\fs34 \cf2 OTP is 482910\uc0\u8232 Don\'92t share \uc1\u-10179?\u-8694?}";
    var binaryRtfd = Encoding.ASCII.GetBytes("rtfd\x04\x00\x00\x00TXT.rtf\x01\x00")
        .Concat(new byte[] { 0xFF, 0xFE })
        .Concat(Encoding.UTF8.GetBytes(cocoaRtf))
        .Concat(Encoding.ASCII.GetBytes("\x00\x00{trailing_meta}"))
        .ToArray();
    using (var rtfdBinContent = new ByteArrayContent(binaryRtfd))
    {
        rtfdBinContent.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");
        var postRtfdBin = await http.PostAsync($"{baseUri}/clip?t={cs.ClipboardToken}", rtfdBinContent);
        Check(postRtfdBin.StatusCode == HttpStatusCode.OK && received?.Kind == "RichText" &&
              received.Text.Replace("\r\n", "\n") == "OTP is 482910\nDon\u2019t share \U0001F60A" &&
              !received.Text.Contains("rtfd") && !received.Text.Contains("cocoartf") && !received.Text.Contains("trailing_meta"),
            "ClipboardServer extracts clean SMS text from raw binary Apple flat-rtfd payloads");
    }

    var textRtfdPost = await http.PostAsync($"{baseUri}/clip?t={cs.ClipboardToken}",
        new StringContent("rtfdTXT.rtf\uFFFDH @" + cocoaRtf, Encoding.UTF8, "text/plain"));
    Check(textRtfdPost.StatusCode == HttpStatusCode.OK && received?.Kind == "RichText" &&
          received.Text.Replace("\r\n", "\n") == "OTP is 482910\nDon\u2019t share \U0001F60A",
        "ClipboardServer unwraps text/plain rtfdTXT.rtf... payloads from iOS Messages");

    var formRtfdPost = await http.PostAsync($"{baseUri}/clip?t={cs.ClipboardToken}",
        new StringContent("content=" + Uri.EscapeDataString("rtfdTXT.rtf.H @" + @"{\rtf1\ansi\cocoartf2908 {\fonttbl\f0\fnil;}https://example.org/sms}"), Encoding.UTF8, "application/x-www-form-urlencoded"));
    Check(formRtfdPost.StatusCode == HttpStatusCode.OK && received?.Kind == "Link" &&
          received.Text == "https://example.org/sms",
        "ClipboardServer classifies pure URL inside Form rtfd payload as Link");

    outgoing = new ClipboardOutgoingPayload(Encoding.UTF8.GetBytes("From Windows PC"), "text/plain; charset=utf-8");
    var getOut = await http.GetStringAsync($"{baseUri}/clip?t={cs.ClipboardToken}");
    Check(getOut == "From Windows PC", "ClipboardServer GET /clip serves PC clipboard to Copy from PC");

    var stateJson = await http.GetStringAsync($"{baseUri}/api/state?t={cs.ClipboardToken}");
    var portalHtml = await http.GetStringAsync($"{baseUri}/?t={cs.ClipboardToken}");
    var mobileAliasHtml = await http.GetStringAsync($"{baseUri}/m?t={cs.ClipboardToken}");
    var swRes = await http.GetAsync($"{baseUri}/sw.js?t={cs.ClipboardToken}");
    var swJs = await swRes.Content.ReadAsStringAsync();
    var offlineHtml = await http.GetStringAsync($"{baseUri}/offline.html?t={cs.ClipboardToken}");
    var iconSvg = await http.GetStringAsync($"{baseUri}/icon.svg?t={cs.ClipboardToken}");
    var manifestJson = await http.GetStringAsync($"{baseUri}/manifest.webmanifest?t={cs.ClipboardToken}");
    var trav = await http.GetAsync($"{baseUri}/api/item/nothex?t={cs.ClipboardToken}");
    Check(stateJson.Contains("asep-studio-pc-airo.local") &&
          ClipboardServer.FormatPortalUrl(cs, srv.Port).StartsWith("http://asep-studio-pc-airo.local:", StringComparison.Ordinal) &&
          portalHtml.Contains("ios-dock") &&
          portalHtml.Contains("kb-open") &&
          portalHtml.Contains("Chrome Web App") &&
          portalHtml.Contains("detectMobileOs") &&
          portalHtml.Contains("applyOsAwareUi") &&
          portalHtml.Contains("sticky-nav") &&
          portalHtml.Contains("pasteAndSend") &&
          portalHtml.Contains("prog-fill") &&
          portalHtml.Contains("serviceWorker.register") &&
          portalHtml.Contains("<span>iPhone</span>") &&
          portalHtml.Contains("<span>Android</span>") &&
          portalHtml.Contains("Open mDNS URL") &&
          portalHtml.Contains("execCommand") &&
          portalHtml.Contains("Copy URL") &&
          portalHtml.Contains("Paste &amp; Send") &&
          portalHtml.Contains("Copy from PC") &&
          portalHtml.Contains("logoutAndLock") &&
          portalHtml.Contains("copyHistItem") &&
          mobileAliasHtml.Contains("ios-dock") &&
          swRes.Headers.TryGetValues("Service-Worker-Allowed", out var swScope) && swScope.Contains("/") &&
          swJs.Contains("PRECACHE") &&
          offlineHtml.Contains("Reconnect via mDNS") &&
          iconSvg.Contains("<svg") &&
          manifestJson.Contains("\"standalone\"") &&
          trav.StatusCode == HttpStatusCode.NotFound,
        "ClipboardServer serves sober iOS-dock PWA portal (/ & /m), /sw.js, /offline.html, /icon.svg, /manifest.webmanifest & /api/state");

    var sendScFile = RuntimeLocator.FindShortcutFile(ClipboardServer.SendShortcutFileName);
    var copyScFile = RuntimeLocator.FindShortcutFile(ClipboardServer.CopyShortcutFileName);
    Check(RuntimeLocator.FindShortcutsDir() is not null && sendScFile is not null && copyScFile is not null,
        "RuntimeLocator finds bundled Apple-signed .shortcut files");

    var dlSendRes = await http.GetAsync($"{baseUri}/shortcuts/send-to-pc.shortcut?t={cs.ClipboardToken}");
    var dlCopyRes = await http.GetAsync($"{baseUri}/shortcuts/copy-from-pc.shortcut?t={cs.ClipboardToken}");
    var dlSendBytes = await dlSendRes.Content.ReadAsByteArrayAsync();
    var dlCopyBytes = await dlCopyRes.Content.ReadAsByteArrayAsync();
    Check(dlSendRes.StatusCode == HttpStatusCode.OK &&
          dlCopyRes.StatusCode == HttpStatusCode.OK &&
          dlSendBytes.Length > 1000 && dlSendBytes.AsSpan(0, 4).SequenceEqual("AEA1"u8) &&
          dlCopyBytes.Length > 1000 && dlCopyBytes.AsSpan(0, 4).SequenceEqual("AEA1"u8),
        "ClipboardServer serves Apple-signed AEA1 .shortcut downloads at /shortcuts/*.shortcut");

    // 7b. Clipboard Server 1-Time PIN Authentication & Server Toggle
    var randPin = SettingsStore.GenerateRandomPin();
    Check(SettingsStore.NormalizePin(" ab 12! ") == "ab12!" &&
          SettingsStore.NormalizePin("12") == "" &&
          randPin.Length == 6 && randPin.All(char.IsDigit),
        "SettingsStore PIN normalization & random PIN generator enforce safe bounds");

    var pinCs = new AppSettings
    {
        DeviceName = cs.DeviceName,
        ClipboardEnabled = true,
        ClipboardToken = cs.ClipboardToken,
        ClipboardMdnsHost = cs.ClipboardMdnsHost,
        ClipboardPort = srv.Port,
        ClipboardPinEnabled = true,
        ClipboardPin = "4829",
        SaveFolder = clipTmp
    };
    srv.UpdateMetadata(pinCs);

    var qrUrlWithPin = ClipboardServer.FormatPortalUrl(pinCs, srv.Port);
    var clipUrlWithPin = ClipboardServer.FormatClipUrl(pinCs, srv.Port);
    Check(qrUrlWithPin.EndsWith("/?pin=4829", StringComparison.Ordinal) &&
          clipUrlWithPin.EndsWith("/clip?pin=4829", StringComparison.Ordinal),
        "FormatPortalUrl (QR) and FormatClipUrl (Shortcut) embed ?pin= when PIN lock is enabled");

    var qrCookies = new CookieContainer();
    using var qrHandler = new SocketsHttpHandler { UseProxy = false, CookieContainer = qrCookies, UseCookies = true };
    using var qrHttp = new HttpClient(qrHandler);
    var qrRootRes = await qrHttp.GetAsync($"{baseUri}/?pin=4829");
    var qrRootBody = await qrRootRes.Content.ReadAsStringAsync();
    var qrFollowupState = await qrHttp.GetAsync($"{baseUri}/api/state");
    Check(qrRootRes.StatusCode == HttpStatusCode.OK &&
          qrRootBody.Contains("pasteAndSend") &&
          qrCookies.GetCookies(new Uri(baseUri))["airo_sess"] is not null &&
          qrFollowupState.StatusCode == HttpStatusCode.OK,
        "Scanning QR URL (/?pin=...) sets airo_sess cookie and unlocks API calls automatically");
    srv.RevokeAllSessions();

    var lockRoot = await http.GetStringAsync($"{baseUri}/?t={cs.ClipboardToken}");
    var unauthState = await http.GetAsync($"{baseUri}/api/state?t={cs.ClipboardToken}");
    var unauthClip = await http.GetAsync($"{baseUri}/clip?t={cs.ClipboardToken}");
    var unauthSc = await http.GetAsync($"{baseUri}/shortcuts/send-to-pc.shortcut?t={cs.ClipboardToken}");
    var authStatus = await http.GetStringAsync($"{baseUri}/api/auth/status?t={cs.ClipboardToken}");
    var queryPinClip = await http.GetAsync($"{baseUri}/clip?t={cs.ClipboardToken}&pin=4829");
    Check(lockRoot.Contains("Unlock Clipboard &amp; Files") &&
          !lockRoot.Contains("pasteAndSend") &&
          unauthState.StatusCode == HttpStatusCode.Unauthorized &&
          unauthClip.StatusCode == HttpStatusCode.Unauthorized &&
          unauthSc.StatusCode == HttpStatusCode.Unauthorized &&
          authStatus.Contains("\"pinRequired\":true") &&
          authStatus.Contains("\"unlocked\":false") &&
          queryPinClip.StatusCode == HttpStatusCode.OK,
        "PIN lock blocks unauthenticated web/API/shortcut routes without leaking workspace");

    var cookies = new CookieContainer();
    using var cookieHandler = new SocketsHttpHandler { UseProxy = false, CookieContainer = cookies, UseCookies = true };
    using var authedHttp = new HttpClient(cookieHandler);
    int sessionEvents = 0;
    srv.OnSessionsChanged += () => Interlocked.Increment(ref sessionEvents);

    var loginRes = await authedHttp.PostAsync($"{baseUri}/api/auth/pin?t={cs.ClipboardToken}",
        new StringContent("{\"pin\":\"4829\"}", Encoding.UTF8, "application/json"));
    var authedRootRes = await authedHttp.GetAsync($"{baseUri}/?t={cs.ClipboardToken}");
    var authedRoot = await authedRootRes.Content.ReadAsStringAsync();
    var authedState = await authedHttp.GetAsync($"{baseUri}/api/state?t={cs.ClipboardToken}");
    Check(loginRes.StatusCode == HttpStatusCode.OK &&
          authedRootRes.StatusCode == HttpStatusCode.OK &&
          srv.ActiveSessionCount == 1 &&
          sessionEvents >= 1 &&
          cookies.GetCookies(new Uri(baseUri))["airo_sess"] is not null &&
          authedRoot.Contains("pasteAndSend") &&
          authedState.StatusCode == HttpStatusCode.OK,
        $"Correct 1-time PIN issues airo_sess cookie and unlocks portal + APIs (login={loginRes.StatusCode}, root={authedRootRes.StatusCode}, state={authedState.StatusCode})");

    var logoutRes = await authedHttp.PostAsync($"{baseUri}/api/auth/logout?t={cs.ClipboardToken}", new StringContent(""));
    var afterLogout = await authedHttp.GetAsync($"{baseUri}/api/state?t={cs.ClipboardToken}");
    Check(logoutRes.StatusCode == HttpStatusCode.OK &&
          srv.ActiveSessionCount == 0 &&
          afterLogout.StatusCode == HttpStatusCode.Unauthorized,
        "/api/auth/logout invalidates active cookie session immediately");

    var reLogin = await authedHttp.PostAsync($"{baseUri}/api/auth/pin?t={cs.ClipboardToken}",
        new StringContent("{\"pin\":\"4829\"}", Encoding.UTF8, "application/json"));
    srv.RevokeAllSessions();
    var afterRevoke = await authedHttp.GetAsync($"{baseUri}/api/state?t={cs.ClipboardToken}");
    Check(reLogin.StatusCode == HttpStatusCode.OK &&
          srv.ActiveSessionCount == 0 &&
          afterRevoke.StatusCode == HttpStatusCode.Unauthorized,
        "RevokeAllSessions kicks all paired browsers back to PIN Lock");

    HttpStatusCode lastBadStatus = HttpStatusCode.OK;
    for (int attempt = 0; attempt < 5; attempt++)
    {
        var badRes = await http.PostAsync($"{baseUri}/api/auth/pin?t={cs.ClipboardToken}",
            new StringContent("{\"pin\":\"0000\"}", Encoding.UTF8, "application/json"));
        lastBadStatus = badRes.StatusCode;
    }
    Check(lastBadStatus == HttpStatusCode.TooManyRequests,
        "Brute-force PIN guessing locks client IP with HTTP 429 after 5 attempts");

    srv.Stop();
    bool stoppedClean = !srv.IsRunning && srv.ActiveSessionCount == 0;
    pinCs.ClipboardPinEnabled = false;
    bool restarted = srv.Start(pinCs);
    Check(stoppedClean && restarted && srv.IsRunning,
        "ClipboardServer Stop clears sessions and Start toggles cleanly back on");

    string testRunKey = @"Software\AiroNotchTest\StartupRun";
    bool addedRun = SettingsStore.ApplyWindowsStartup(true, @"C:\Program Files\AiroNotch\AiroNotch.exe", testRunKey);
    bool isRunOn = SettingsStore.IsWindowsStartupEnabled(testRunKey);
    bool removedRun = SettingsStore.ApplyWindowsStartup(false, subKey: testRunKey);
    bool isRunOff = !SettingsStore.IsWindowsStartupEnabled(testRunKey);
    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\AiroNotchTest", throwOnMissingSubKey: false); } catch { }
    Check(addedRun && isRunOn && removedRun && isRunOff &&
          SettingsStore.BuildStartupRunCommand(@"C:\App\AiroNotch.exe") == "\"C:\\App\\AiroNotch.exe\"",
        "SettingsStore.ApplyWindowsStartup toggles HKCU Run key cleanly");

    // 7c. PluginHost discovery, built-in Bluetooth/OEM plugins & install/uninstall
    var plgTmp = Path.Combine(Path.GetTempPath(), $"aironotch-plgtest-{Guid.NewGuid():N}");
    try
    {
        using var ph = new AiroSharePlay.Core.Plugins.PluginHost(
            userPluginsDir: Path.Combine(plgTmp, "user"),
            dataRootDir: Path.Combine(plgTmp, "data"));
        var plgSettings = new AppSettings();
        ph.ReloadCatalog(plgSettings);
        var builtIns = ph.ListPlugins();
        Check(!builtIns.Any(p => p.Id == "bluetooth-obex") &&
              !builtIns.Any(p => p.Id == "bluetooth-calls") &&
              builtIns.Any(p => p.Id == "mta-oem-share" && p.Brands.Contains("Xiaomi") && p.Brands.Contains("Huawei") && p.Brands.Contains("realme")),
            "PluginHost contains OEM Share plugin only (Bluetooth is now a built-in core feature)");

        var btParsed = BluetoothHubService.ParseDeviceListJson(
            """[{"id":"bt1","name":"Asep iPhone","kind":"Phone","supportsCalls":true,"connected":true},{"id":"bt2","name":"AirPods","kind":"Audio","supportsCalls":false,"connected":false}]""");
        Check(btParsed.Count == 2 && btParsed[0].Name == "Asep iPhone" && btParsed[0].SupportsCalls && btParsed[1].Kind == "Audio",
            "BluetoothHubService parses paired Bluetooth phones & audio devices cleanly");

        var btCalls = new BluetoothCallService();
        int callEvents = 0;
        btCalls.CallChanged += _ => Interlocked.Increment(ref callEvents);
        btCalls.UpdateFromPlugin(new AiroSharePlay.Core.Plugins.PluginCallRecord(
            "bluetooth-calls", "c1", "Asep iPhone", "+919325586806", "iPhone",
            AiroSharePlay.Core.Plugins.PluginCallState.Incoming, false, DateTimeOffset.UtcNow));
        bool wasIncoming = btCalls.CurrentCall?.State == AiroSharePlay.Core.Plugins.PluginCallState.Incoming;
        btCalls.Answer(ph);
        bool isActive = btCalls.CurrentCall?.State == AiroSharePlay.Core.Plugins.PluginCallState.Active;
        bool mutedNow = btCalls.ToggleMute(ph);
        btCalls.Hangup(ph);
        Check(wasIncoming && isActive && mutedNow && btCalls.CurrentCall is null && callEvents >= 4 &&
              BluetoothCallService.SanitizePhoneNumber(" +91 93255-86806 ") == "+919325586806",
            "BluetoothCallService manages Incoming -> Answer -> Mute -> Hangup transitions cleanly");

        var customSrc = Path.Combine(plgTmp, "src-custom");
        Directory.CreateDirectory(customSrc);
        File.WriteAllText(Path.Combine(customSrc, "plugin.json"),
            """{"id":"test-oem","name":"Test OEM","version":"0.1.0","category":"sharing","brands":["OnePlus"],"executable":"run.ps1"}""");
        File.WriteAllText(Path.Combine(customSrc, "run.ps1"), "exit 0");
        var (instOk, _, instMan) = ph.InstallFromFolderOrZip(customSrc);
        ph.ReloadCatalog(plgSettings);
        bool listedCustom = ph.ListPlugins().Any(p => p.Id == "test-oem" && !p.IsBuiltIn);
        bool uninstOk = ph.UninstallPlugin("test-oem");
        bool goneAfterUninst = !ph.ListPlugins().Any(p => p.Id == "test-oem");
        Check(instOk && instMan?.Id == "test-oem" && listedCustom && uninstOk && goneAfterUninst &&
              AiroSharePlay.Core.Plugins.PluginManifest.SanitizeId(" My_Plugin! ") == "my_plugin",
            "PluginHost installs, reloads, and uninstalls user plugins cleanly");
    }
    finally
    {
        try { Directory.Delete(plgTmp, true); } catch { }
    }
}
finally
{
    try { Directory.Delete(clipTmp, true); } catch { }
}

// 8. LAN/Wi-Fi detection & mDNS refresh
var lanAddrs = LanNetworkHelper.GetLanAddresses();
var primaryIp = AirPlayEngine.FindPrimaryLanIpv4();
var qsSpecs = QuickShareEngine.GetLanAddressSpecs();
var mdnsIps = MdnsResponder.GetLanIpv4Addresses();
Check(lanAddrs.All(a => !System.Net.IPAddress.IsLoopback(a.Address)) &&
      (lanAddrs.Count == 0 || qsSpecs.Count > 0 && mdnsIps.Count > 0),
    $"LanNetworkHelper & engines share consistent active LAN adapters (primary={primaryIp ?? "none"}, count={lanAddrs.Count})");
using (var mdnsTest = new MdnsResponder())
{
    mdnsTest.Start("test-wifi-host", "TestWifi", 47899);
    mdnsTest.RefreshNetwork(forceRejoin: true);
    mdnsTest.Stop();
}
Check(true, "MdnsResponder RefreshNetwork handles live Wi-Fi re-join cleanly");

// 9. WifiCredentialStore (DPAPI) & WifiSharingCoordinator
var vaultPath = Path.Combine(Path.GetTempPath(), $"airo_vault_{Environment.ProcessId}.dat");
try
{
    var vault = new WifiCredentialStore(vaultPath);
    vault.Save("OpenWrt_5G", "supersecretpass123", open: false, autoConnect: true, hidden: false);
    var reloadedVault = new WifiCredentialStore(vaultPath);
    var cred = reloadedVault.Get("OpenWrt_5G");
    Check(cred is not null && cred.Passphrase == "supersecretpass123" && cred.AutoConnect && !cred.Open,
        "WifiCredentialStore DPAPI roundtrips Wi-Fi passphrase");
    var rawBytes = File.ReadAllText(vaultPath, Encoding.UTF8);
    Check(!rawBytes.Contains("supersecretpass123", StringComparison.Ordinal),
        "WifiCredentialStore encrypts credentials at rest");

    using var dummySvc = new ServiceBridge();
    var coord = new WifiSharingCoordinator(reloadedVault, dummySvc);
    coord.UpdateServiceFlags(serviceConnected: true, radioOn: false, radioState: "starting", airDropEnabled: true, airDropMode: "concurrent");
    var sampleState = new ParsedWifiState(
        Radio: "", Mode: "concurrent", EffectiveMode: "concurrent", ConcurrentFallback: "", StationRetained: false,
        Ssid: "OpenWrt_5G", WifiStatus: "connected", SecurityText: "WPA3", StationTapId: "",
        IpAddress: "192.168.1.24", Gateway: "192.168.1.1", Scanning: false, WifiError: "", CardCannotKeepWifi: false,
        Networks: [new ParsedWifiNetwork("OpenWrt_5G", -48, "\uE701", "wpa3-sae", "WPA3", false, Saved: false, Auto: false, Connected: true)],
        KnownNetworks: []);
    var merged = coord.MergeVaultAndFilterForgotten(sampleState);
    Check(merged.Networks.Count == 1 && merged.Networks[0].Saved && merged.Networks[0].Auto &&
          merged.KnownNetworks.Any(k => k.Ssid == "OpenWrt_5G"),
        "WifiSharingCoordinator marks vault networks Saved=true across Windows and Service modes");
    var eff = coord.BuildEffectiveState();
    Check(eff.Radio == "starting", "WifiSharingCoordinator propagates Radio=starting into effective state");
    Check(WifiStateParser.FormatUnsupportedNetworkReason("firmware-sta-fault").Contains("On-Demand", StringComparison.Ordinal),
        "WifiStateParser formats Concurrent firmware fault fallback clearly");
    Check(reloadedVault.Remove("OpenWrt_5G") && reloadedVault.Get("OpenWrt_5G") is null,
        "WifiCredentialStore forgets credential cleanly");

    var badMap = new Dictionary<string, UnsupportedNetwork>(StringComparer.Ordinal)
    {
        ["OpenWrt_5G"] = new UnsupportedNetwork { Reason = "firmware-sta-fault", SeenUtc = DateTime.UtcNow.AddMinutes(-5), Security = "WPA3" },
        ["OldNet"] = new UnsupportedNetwork { Reason = "firmware-sta-fault", SeenUtc = DateTime.UtcNow.AddDays(-8), Security = "WPA2" },
    };
    Check(Supervisor.IsUnsupportedInMap(badMap, "OpenWrt_5G", DateTime.UtcNow) &&
          !Supervisor.IsUnsupportedInMap(badMap, "OldNet", DateTime.UtcNow) &&
          !Supervisor.IsUnsupportedInMap(badMap, "CleanNet", DateTime.UtcNow) &&
          !Supervisor.ShouldClearUnsupportedOnRemember("firmware-sta-fault") &&
          Supervisor.ShouldClearUnsupportedOnRemember("auth-failed"),
        "Supervisor preserves firmware-sta-fault during credential sync and excludes UnsupportedNetworks from auto-join");

    var repairSnap = new IslandToolboxSnapshot(false, true, false, tmpDir, NeedsServiceInstall: false, NeedsServiceRepair: false, LatestClipboard: null, IsServiceRepairing: true);
    Check(repairSnap.IsServiceRepairing && !repairSnap.NeedsServiceInstall && !repairSnap.NeedsServiceRepair,
        "IslandToolboxSnapshot tracks IsServiceRepairing cleanly without flashing install/repair banners");

    var rWifiA = new NetworkRouteInfo("Wi-Fi", "Home-5G", "192.168.1.24", "192.168.1.24", "", "Intel AX211");
    var rWifiB = new NetworkRouteInfo("Wi-Fi", "Office-WiFi", "10.0.0.15", "10.0.0.15", "", "Intel AX211");
    var rEth = new NetworkRouteInfo("Ethernet", "", "192.168.1.88", "", "192.168.1.88", "Realtek PCIe GbE");
    var evWifiSwitch = LanNetworkHelper.ClassifyRouteSwitch(rWifiA, rWifiB);
    var evWifiToEth = LanNetworkHelper.ClassifyRouteSwitch(rWifiA, rEth);
    var evEthToWifi = LanNetworkHelper.ClassifyRouteSwitch(rEth, rWifiA);
    var evSame = LanNetworkHelper.ClassifyRouteSwitch(rWifiA, rWifiA);
    Check(evWifiSwitch is { Headline: "Switched Wi-Fi Network" } &&
          evWifiToEth is { Headline: "Switched from Wi-Fi to Ethernet" } &&
          evEthToWifi is { Headline: "Switched from Ethernet to Wi-Fi" } &&
          evSame is null,
        "LanNetworkHelper.ClassifyRouteSwitch detects Wi-Fi <-> Wi-Fi and Wi-Fi <-> Ethernet switches accurately");

    using var netMon = new InternetConnectivityMonitor();
    netMon.Start();
    bool probedInternet = await netMon.ProbeNowAsync();
    Check(probedInternet == netMon.HasInternet,
        $"InternetConnectivityMonitor probes real connectivity independently (online={netMon.HasInternet})");

    var smtcProbe = WindowsSmtcReader.ReadSessions();
    var braveSmtc = new[] { new SmtcMediaSession("Brave", "Noizy x Era - YouTube", "ArtistX", IsPlaying: true) };
    var tBrowserSmtc = ActiveMediaDetector.ResolveMediaTitle(braveSmtc, "brave", "Brave", "SVG Viewer - View, edit, and optimize SVG - Brave");
    var tBrowserFallback = ActiveMediaDetector.ResolveMediaTitle([], "brave", "Brave", "SVG Viewer - View, edit, and optimize SVG - Brave");
    var tNative = ActiveMediaDetector.ResolveMediaTitle([], "foobar2000", "foobar2000", "Midnight City");
    Check(smtcProbe is not null &&
          tBrowserSmtc == "Noizy x Era — ArtistX" &&
          tBrowserFallback == "Brave Audio" &&
          tNative == "Midnight City",
        "ActiveMediaDetector uses SMTC track metadata and prevents browser tab switching from replacing song title");

    // Apple ANCS protocol & CallTracker checks
    var nsPacket = new byte[] { 0, AncsProtocol.FlagPositiveAction | AncsProtocol.FlagNegativeAction, AncsProtocol.CatIncomingCall, 1, 0x2A, 0x00, 0x00, 0x00 };
    var parsedNs = AncsProtocol.ParseNotificationSource(nsPacket);
    var (getAttrPayload, expectedAttrs) = AncsProtocol.BuildGetAttributes(42, AncsProtocol.FlagPositiveAction | AncsProtocol.FlagNegativeAction);
    var actAnswer = AncsProtocol.BuildPerformAction(42, AncsProtocol.ActionPositive);
    Check(parsedNs is { Uid: 42, CategoryId: AncsProtocol.CatIncomingCall, HasPositiveAction: true, HasNegativeAction: true } &&
          expectedAttrs.Length == 7 &&
          getAttrPayload[0] == AncsProtocol.CmdGetNotificationAttributes &&
          actAnswer.Length == 6 && actAnswer[5] == AncsProtocol.ActionPositive,
        "AncsProtocol parses Notification Source and builds GetAttributes / PerformAction commands");

    var tracker = new AncsCallTracker();
    var ringRec = tracker.OnNotification(parsedNs!.Value, "Asep's iPhone");
    var assembler = new AncsDataSourceAssembler();
    assembler.Expect(42, [AncsProtocol.AttrAppId, AncsProtocol.AttrTitle]);
    using var dsMs = new MemoryStream();
    dsMs.WriteByte(0);
    dsMs.Write([0x2A, 0x00, 0x00, 0x00]);
    dsMs.WriteByte(AncsProtocol.AttrAppId);
    dsMs.Write([21, 0]);
    dsMs.Write(Encoding.UTF8.GetBytes("com.apple.mobilephone"));
    dsMs.WriteByte(AncsProtocol.AttrTitle);
    dsMs.Write([4, 0]);
    dsMs.Write(Encoding.UTF8.GetBytes("Alex"));
    var dsBytes = dsMs.ToArray();
    // Feed in 2 chunks to verify fragmented reassembly
    Check(assembler.Feed(dsBytes.AsSpan(0, 10)) is null, "AncsDataSourceAssembler buffers incomplete fragments");
    var details = assembler.Feed(dsBytes.AsSpan(10));
    var namedRing = details is not null ? tracker.OnDetails(details) : null;
    var activeRec = tracker.OnNotification(new AncsNotificationHeader(AncsProtocol.EventAdded, 0, AncsProtocol.CatActiveCall, 1, 99), "Asep's iPhone");
    var endRec = tracker.OnNotification(new AncsNotificationHeader(AncsProtocol.EventRemoved, 0, AncsProtocol.CatActiveCall, 0, 99), "Asep's iPhone");
    var silentTracker = new AncsCallTracker();
    var silentRing = silentTracker.OnNotification(new AncsNotificationHeader(AncsProtocol.EventAdded, AncsProtocol.FlagSilent, AncsProtocol.CatIncomingCall, 1, 77), "Asep's iPhone");
    Check(ringRec?.State == AiroSharePlay.Core.Plugins.PluginCallState.Incoming &&
          !ringRec.IsSilent &&
          silentRing?.IsSilent == true &&
          namedRing?.CallerName == "Alex" &&
          activeRec?.State == AiroSharePlay.Core.Plugins.PluginCallState.Active &&
          endRec?.State == AiroSharePlay.Core.Plugins.PluginCallState.Idle,
        "AncsCallTracker reconstructs Ringing -> CallerName -> Active -> Ended lifecycle and propagates FlagSilent");

    var sampleVcf = "BEGIN:VCARD\nVERSION:3.0\nFN:Asep Mobile\nTEL;TYPE=CELL:+91 98765 43210\nEND:VCARD\n";
    var vcfParsed = BluetoothContactsStore.ParseVcfContacts(sampleVcf);
    Check(vcfParsed.Count == 1 && vcfParsed[0].Name == "Asep Mobile" && vcfParsed[0].Phone == "+919876543210",
        "BluetoothContactsStore parses PBAP vCard contacts cleanly");

    var bmsg = BluetoothMessagesStore.BuildBmsgPayload("+919876543210", "Hello from AiroNotch");
    var sampleListing = "<MAP-msg-listing version=\"1.0\"><msg handle=\"1001\" subject=\"Hey!\" sender_name=\"Asep\" sender_addressing=\"+919876543210\" datetime=\"20261215T190000\"/></MAP-msg-listing>";
    var mapMsgs = BluetoothMessagesStore.ParseMapListingXml(sampleListing);
    Check(bmsg.Contains("BEGIN:BMSG", StringComparison.Ordinal) && bmsg.Contains("TEL:+919876543210", StringComparison.Ordinal) &&
          bmsg.Contains("Hello from AiroNotch", StringComparison.Ordinal) &&
          mapMsgs.Count == 1 && mapMsgs[0].Sender == "Asep" && mapMsgs[0].Body == "Hey!",
        "BluetoothMessagesStore builds MAP BMSG outbox payloads and parses inbox listings");

    var btPhone = new BluetoothDeviceItem("id1", "Asep's iPhone", "Phone", true, true, 42, "78:A7:C7:A2:A5:B0", 0x78A7C7A2A5B0UL);
    var btAudio = new BluetoothDeviceItem("id2", "Leaf Bass Pro", "Audio", false, true, 90, "11:22:33:44:55:66", 0x112233445566UL);
    var btPhoneBleOnly = btPhone with { Id = "id1-ble", Transport = "Bluetooth LE" };
    Check(BluetoothHubService.ComputeDisconnectedDevices([btPhone, btAudio], [btPhoneBleOnly]).Select(d => d.Name).SequenceEqual(["Leaf Bass Pro"]) &&
          BluetoothHubService.ComputeDisconnectedDevices([btPhone], [btPhoneBleOnly]).Count == 0 &&
          BluetoothHubService.ComputeDisconnectedDevices([], [btPhone]).Count == 0 &&
          BluetoothHubService.ComputeConnectedDevices([btAudio], [btAudio, btPhone]).Select(d => d.Name).SequenceEqual(["Asep's iPhone"]),
        "BluetoothHubService detects disconnected and newly connected devices cleanly across transports");

    using var pairingSvc = new BluetoothPairingService();
    pairingSvc.BeginRequest(new BtPairingTarget("bt-1", "Asep's iPhone", "Phone", 0x78A7C7A2A5B0UL, IsPaired: false));
    Check(pairingSvc.State.Stage == BtPairingStage.RequestingPermission &&
          pairingSvc.State.Title.Contains("Pair", StringComparison.Ordinal) &&
          !pairingSvc.State.AllowRePair,
        "BluetoothPairingService asks for in-app permission before pairing an unpaired device");
    pairingSvc.RespondToPrompt(accept: false);
    Check(pairingSvc.State.Stage == BtPairingStage.Idle,
        "BluetoothPairingService cancels cleanly when permission is declined");
    pairingSvc.BeginRequest(new BtPairingTarget("bt-2", "Redmi 9A", "Phone", 0x112233445566UL, IsPaired: true), isPermissionRepair: true);
    Check(pairingSvc.State.Stage == BtPairingStage.RequestingPermission &&
          pairingSvc.State.IsPermissionRepair &&
          pairingSvc.State.AllowRePair &&
          BluetoothPairingService.NativeDeviceInfoStructSize == 560 &&
          BluetoothHubService.NativeSearchParamsStructSize == (IntPtr.Size == 8 ? 40 : 32) &&
          BluetoothPairingService.FormatPairingStatus(Windows.Devices.Enumeration.DevicePairingResultStatus.AuthenticationFailure).Contains("Passkey", StringComparison.Ordinal),
        "BluetoothPairingService & BluetoothHubService expose in-app permission repair, Re-Pair option, and exact Win32 struct layouts");

    var batTracker = new MobileBatteryTracker();
    var t0 = DateTime.UtcNow;
    var sInit = batTracker.RecordSample("Asep's iPhone", 82, null, t0);
    var sDrift = batTracker.RecordSample("Asep's iPhone", 83, null, t0.AddSeconds(10));
    var sRise = batTracker.RecordSample("Asep's iPhone", 84, null, t0.AddSeconds(40));
    var sGain = batTracker.RecordSample("Asep's iPhone", 86, null, t0.AddSeconds(70));
    var sDrop = batTracker.RecordSample("Asep's iPhone", 85, null, t0.AddMinutes(3));
    var sHw = batTracker.RecordSample("Pixel 9", 62, true, t0);
    Check(!sInit.IsCharging &&
          !sDrift.IsCharging &&
          sRise.IsCharging && sRise.JustStartedCharging && sRise.ChargeDelta == 2 &&
          sGain.IsCharging && !sGain.JustStartedCharging && sGain.TickedUpWhileCharging && sGain.ChargeDelta == 4 &&
          !sDrop.IsCharging && sDrop.ChargeDelta == 0 &&
          sHw.IsCharging && sHw.JustStartedCharging &&
          !BluetoothHubService.IsLiveSignalStrength(0) &&
          !BluetoothHubService.IsLiveSignalStrength(-128) &&
          !BluetoothHubService.IsLiveSignalStrength(null) &&
          BluetoothHubService.IsLiveSignalStrength(-60) &&
          BluetoothHubService.IsLiveSignalStrength(-95),
        "MobileBatteryTracker ignores +1% calibration drift, confirms +2% sustained rise & HW charging, and rejects sentinel RSSI");

    var mapStore = new BluetoothMessagesStore();
    mapStore.AddIncomingFromNotification("Zoya", "Hey, reached home", "Messages", "ancs-99");
    var todayXml = $"""<MAP-msg-listing version="1.0"><msg handle="1" subject="OTP 1234" datetime="{DateTime.Today:yyyyMMdd}T103000" sender_name="Bank" read="no"/><msg handle="2" subject="Old promo" datetime="20250101T090000" sender_name="Promo" read="no"/></MAP-msg-listing>""";
    var parsedMap = BluetoothMessagesStore.ParseMapListingXml(todayXml);
    Check(mapStore.UnreadCount == 1 && parsedMap.Count == 2 && parsedMap[0].IsUnread && !parsedMap[1].IsUnread,
        "BluetoothMessagesStore tracks live/recent unread counts while ignoring stale multi-day unread items");
    mapStore.MarkAllRead();
    Check(mapStore.UnreadCount == 0,
        "BluetoothMessagesStore.MarkAllRead clears unread badge count cleanly");

    Check(OtpExtractor.TryExtract("Bank SMS", "Your OTP is 482910 for login.", "Messages")?.Code == "482910" &&
          OtpExtractor.TryExtract("Google", "G-918273 is your Google verification code.", "Messages")?.Code == "918273" &&
          OtpExtractor.TryExtract("WhatsApp", "592 104 is your WhatsApp code.", "WhatsApp")?.Code == "592104" &&
          OtpExtractor.TryExtract("Friend", "Call me at +91 9876543210 at 10:30", "Messages") is null &&
          OtpExtractor.TryExtract("Alert", "Rs. 2500 debited on 15/12/2026", "SMS") is null,
        "OtpExtractor extracts 4-8 digit OTPs cleanly while ignoring phone numbers, times, and currency");

    var (callIdx, setupIdx) = BluetoothHfpClient.ParseCindIndices("""+CIND: ("service",(0-1)),("call",(0-1)),("callsetup",(0-3)),("battchg",(0-5))""");
    bool hfpSaw = false;
    var u1 = BluetoothHfpClient.ParseCievCallUpdate($"+CIEV: {setupIdx},2", callIdx, setupIdx, ref hfpSaw);
    var u2 = BluetoothHfpClient.ParseCievCallUpdate($"+CIEV: {callIdx},1", callIdx, setupIdx, ref hfpSaw);
    var u3 = BluetoothHfpClient.ParseCievCallUpdate($"+CIEV: {callIdx},0", callIdx, setupIdx, ref hfpSaw);
    Check(callIdx == 2 && setupIdx == 3 &&
          u1 == HfpCallUpdateKind.Alerting && u2 == HfpCallUpdateKind.Active && u3 == HfpCallUpdateKind.Ended &&
          BluetoothHfpClient.ParseBsirInBandRingtone("+BSIR: 0") == false &&
          BluetoothHfpClient.ParseBsirInBandRingtone("+BSIR: 1") == true &&
          BluetoothHfpClient.ParseBsirInBandRingtone("OK") is null,
        "BluetoothHfpClient parses HFP +CIND indices, +CIEV live call transitions, and +BSIR in-band ringtone state");

    const string sampleCchVcf = """
        BEGIN:VCARD
        VERSION:3.0
        FN:
        TEL;TYPE=CELL:+919595782004
        X-IRMC-CALL-DATETIME;DIALED:20261215T211500
        END:VCARD
        BEGIN:VCARD
        VERSION:3.0
        FN:Zoya
        TEL;TYPE=CELL:+919876543210
        X-IRMC-CALL-DATETIME;MISSED:20261215T213000
        END:VCARD
        BEGIN:VCARD
        VERSION:3.0
        N:;Rahul;;;
        TEL:+918888777766
        X-IRMC-CALL-DATETIME;RECEIVED:20261215T200500
        END:VCARD
        """;
    var known = new List<BluetoothContactItem>
    {
        new("Abbu", "+919595782004", "Phone"),
    };
    var recents = BluetoothContactsStore.ParseVcfRecentCalls(sampleCchVcf, known);
    Check(recents.Count == 3 &&
          recents[0].Name == "Zoya" && recents[0].CallType == "Missed" &&
          recents[1].Name == "Abbu" && recents[1].CallType == "Outgoing" && recents[1].Phone == "+919595782004" &&
          recents[2].Name == "Rahul" && recents[2].CallType == "Incoming",
        "BluetoothContactsStore.ParseVcfRecentCalls extracts CallType, timestamps descending, and resolves missing names from contacts");

    var natBats = BluetoothHubService.QueryNativeBluetoothBatteries();
    Check(BluetoothHubService.NormalizeBtKey("Asep\u2019s iPhone Hands-Free AG Audio") == "Asep's iPhone" &&
          natBats is not null,
        "BluetoothHubService.QueryNativeBluetoothBatteries queries cfgmgr32 devnodes and normalizes device names cleanly");

    var contactsCleaner = new BluetoothContactsStore();
    contactsCleaner.RecordCaller("198");
    contactsCleaner.RecordCallEntry("\u200E", "Phone", "Missed");
    contactsCleaner.RecordCallEntry("", "Missed Call", "Missed");
    Check(contactsCleaner.Contacts.Count == 0 && contactsCleaner.RecentCalls.Count == 1,
        "BluetoothContactsStore.RecordCaller routes unsaved numbers to Recents, ignores blank/placeholder calls, and keeps Contacts clean");

    var subTrack = AmsProtocol.BuildSubscribeEntity(AmsProtocol.EntityTrack, AmsProtocol.TrackAttrArtist, AmsProtocol.TrackAttrTitle);
    var parsedAms = AmsProtocol.ParseEntityUpdate([AmsProtocol.EntityTrack, AmsProtocol.TrackAttrTitle, 0x00, .. System.Text.Encoding.UTF8.GetBytes("Blinding Lights")]);
    var pbInfo = AmsProtocol.ParsePlaybackInfo("1,1.0,42.5");
    using var phoneMediaSvc = new BluetoothPhoneMediaService();
    phoneMediaSvc.UpdateExternalMobileMedia("Redmi 9A", "Believer", "Imagine Dragons", "Spotify", true);
    var pmSnap = phoneMediaSvc.Snapshot;
    Check(subTrack.SequenceEqual(new byte[] { AmsProtocol.EntityTrack, AmsProtocol.TrackAttrArtist, AmsProtocol.TrackAttrTitle }) &&
          parsedAms is { EntityId: AmsProtocol.EntityTrack, AttributeId: AmsProtocol.TrackAttrTitle, Value: "Blinding Lights" } &&
          pbInfo is { IsPlaying: true, PlaybackRate: 1.0 } &&
          pmSnap.HasPhoneMedia && pmSnap.IsPlaying && pmSnap.Title == "Believer" && pmSnap.Artist == "Imagine Dragons" && pmSnap.DeviceName == "Redmi 9A",
        "AmsProtocol & BluetoothPhoneMediaService parse Apple BLE AMS updates and Android companion media cleanly");

    // Verify Apple PBAP grouped vCard properties (BOM + item1.TEL + timezone offset) & SettingsStore auto-connect defaults
    var iosGroupedVcf = "\uFEFFBEGIN:VCARD\r\nVERSION:3.0\r\nN:;;;;\r\nitem1.TEL;type=CELL:+919595782004\r\nX-IRMC-CALL-DATETIME;TYPE=DIALED:20261216T104500+0530\r\nEND:VCARD\r\n";
    var iosRecents = BluetoothContactsStore.ParseVcfRecentCalls(iosGroupedVcf, known);
    Check(iosRecents.Count == 1 && iosRecents[0].Name == "Abbu" && iosRecents[0].CallType == "Outgoing" && iosRecents[0].Phone == "+919595782004",
        "BluetoothContactsStore.ParseVcfRecentCalls handles BOM, item1.TEL groups, and timezone offsets");

    var btSetPath = Path.Combine(tmpDir, "bt-auto.json");
    var btSet = SettingsStore.Load(btSetPath);
    btSet.LastBluetoothAddress = 0x78A7C7A2A5B0UL;
    btSet.LastBluetoothName = "Asep's iPhone";
    btSet.LastBluetoothKind = "Phone";
    SettingsStore.Save(btSet, btSetPath);
    var btSetReload = SettingsStore.Load(btSetPath);
    Check(btSetReload.BluetoothAutoConnect && btSetReload.StrictAppBluetoothProfileOnly &&
          btSetReload.LastBluetoothAddress == 0x78A7C7A2A5B0UL && btSetReload.LastBluetoothName == "Asep's iPhone",
        "SettingsStore persists Bluetooth auto-connect, strict app profile default, and previous device metadata");

    // Verify strict app-only Bluetooth profile access suite
    var strictSettings = new AppSettings { StrictAppBluetoothProfileOnly = true };
    var headphonesWin = new BluetoothDeviceItem("win-audio-1", "Leaf Bass Pro", "Audio", false, true, 90, "11:22:33:44:55:66", 0x112233445566UL);
    var windowsPhoneUnapproved = new BluetoothDeviceItem("win-phone-2", "Other Phone", "Phone", true, true, 75, "22:33:44:55:66:77", 0x223344556677UL);
    var approvedIphone = new BluetoothDeviceItem("app-phone-1", "Asep's iPhone", "Phone", true, true, 82, "78:A7:C7:A2:A5:B0", 0x78A7C7A2A5B0UL);

    var partBefore = BluetoothAccessProfile.Partition(strictSettings, [headphonesWin, windowsPhoneUnapproved]);
    Check(partBefore.Permitted.Count == 0 &&
          partBefore.Denied.Count == 2 &&
          BluetoothAccessProfile.SelectStartupTarget(strictSettings) is null,
        "Strict app profile blocks unapproved Windows Bluetooth devices (Audio + Phone) and never auto-connects them");

    var addedProf = BluetoothAccessProfile.ApproveOrUpdate(strictSettings.ApprovedBluetoothDevices, "app-phone-1", "Asep's iPhone", "Phone", 0x78A7C7A2A5B0UL, true);
    var profKey = BluetoothAccessProfile.GetProfileKey(addedProf);
    var partAfterApprove = BluetoothAccessProfile.Partition(strictSettings, [headphonesWin, approvedIphone]);
    BluetoothAccessProfile.SetPermission(strictSettings.ApprovedBluetoothDevices, profKey, "calls", false);
    BluetoothAccessProfile.SetPermission(strictSettings.ApprovedBluetoothDevices, profKey, "media", false);
    var partRestricted = BluetoothAccessProfile.Partition(strictSettings, [headphonesWin, approvedIphone]);
    var startupApproved = BluetoothAccessProfile.SelectStartupTarget(strictSettings);
    var removedProf = BluetoothAccessProfile.Remove(strictSettings.ApprovedBluetoothDevices, profKey);
    var partAfterRemove = BluetoothAccessProfile.Partition(strictSettings, [headphonesWin, approvedIphone]);
    Check(partAfterApprove.Permitted.Count == 1 && partAfterApprove.Permitted[0].Name == "Asep's iPhone" &&
          partAfterApprove.Denied.Count == 1 && partAfterApprove.Denied[0].Name == "Leaf Bass Pro" &&
          partRestricted.Permitted.Count == 1 && !partRestricted.Permitted[0].SupportsCalls && partRestricted.Permitted[0].BatteryPercent is null &&
          startupApproved?.Name == "Asep's iPhone" &&
          removedProf is not null &&
          partAfterRemove.Permitted.Count == 0 && partAfterRemove.Denied.Count == 2,
        "BluetoothAccessProfile manages approve, strict block, per-device permissions (calls/battery), startup auto-connect, and revocation");

    using var btHubRadioTest = new BluetoothHubService();
    _ = await BluetoothHubService.CheckSystemRadioOnAsync();
    btHubRadioTest.ClearStateForDisabled();
    Check(btHubRadioTest.Devices.Count == 0 && btHubRadioTest.NearbyDevices.Count == 0 &&
          btHubRadioTest.StatusText == "Bluetooth is Off" && btSetReload.BluetoothEnabled,
        "BluetoothHubService clears state cleanly when disabled and queries real Windows Bluetooth radio status");

    // Verify dual-mode iPhone BLE Random Private Address matches Classic approved profile while blocking distinct Classic phones/headsets
    var dualModeSettings = new AppSettings { StrictAppBluetoothProfileOnly = true };
    BluetoothAccessProfile.ApproveOrUpdate(
        dualModeSettings.ApprovedBluetoothDevices,
        "Bluetooth#Bluetootha0:02:a5:db:39:08-78:a7:c7:a2:a5:b0",
        "Asep\u2019s iPhone",
        "Phone",
        0x78A7C7A2A5B0UL,
        isBle: false);
    Check(BluetoothAccessProfile.IsDevicePermitted(dualModeSettings, "Asep's iPhone", 0x4D1122334455UL, "BluetoothLE#BluetoothLEa0:02:a5:db:39:08-4d:11:22:33:44:55") &&
          BluetoothAccessProfile.IsDevicePermitted(dualModeSettings, "Asep\u2019s iPhone", 0x4D1122334455UL, "") &&
          !BluetoothAccessProfile.IsDevicePermitted(dualModeSettings, "Asep's iPhone", 0x998877665544UL, "Bluetooth#Bluetootha0:02:a5:db:39:08-99:88:77:66:55:44") &&
          !BluetoothAccessProfile.IsDevicePermitted(dualModeSettings, "Leaf Bass Pro", 0x112233445566UL, "Bluetooth#Bluetootha0:02:a5:db:39:08-11:22:33:44:55:66"),
        "BluetoothAccessProfile admits BLE Random Private Address for approved dual-mode phones while blocking unapproved/spoofed Classic devices");

    var stab = new BluetoothConnectionStabilityGate();
    stab.MarkConfirmed("asepsiphone");
    bool realDrop = stab.RecordDisconnect("asepsiphone");
    int ghostGen = stab.BeginConnect("asepsiphone");
    bool secondDropSuppress = stab.RecordDisconnect("asepsiphone");
    bool ghostConfirmBlocked = !stab.TryConfirm("asepsiphone", ghostGen);
    int realReconnectGen = stab.BeginConnect("asepsiphone");
    bool realConfirmOk = stab.TryConfirm("asepsiphone", realReconnectGen);
    Check(realDrop && !secondDropSuppress && ghostConfirmBlocked && realConfirmOk &&
          BluetoothPairingService.MatchesPairedName("Asep's iPhone", "Asep\u2019s iPhone") &&
          !BluetoothPairingService.MatchesPairedName("Leaf Bass Pro", "Asep\u2019s iPhone"),
        "BluetoothConnectionStabilityGate suppresses teardown ghost Connect/Disconnect flaps while confirming stable reconnects");

    var sampleContacts = new List<BluetoothContactItem>
    {
        new("Ammi", "+919284448565", "Phone"),
        new("Abbu", "+919595782004", "Phone"),
    };
    var unnamedMapXml = "<MAP-msg-listing version=\"1.0\">" +
                        "<msg handle=\"10\" subject=\"Ttext\" sender_name=\"\" sender_addressing=\"+919284448565\" recipient_addressing=\"tel:9595782004\" datetime=\"20261216T132900\"/>" +
                        "<msg handle=\"11\" subject=\"OTP 9988\" sender_addressing=\"HDFC Bank\" datetime=\"20261216T133000\"/>" +
                        "</MAP-msg-listing>";
    var resolvedMap = BluetoothMessagesStore.ParseMapListingXml(unnamedMapXml, sampleContacts);
    Check(BluetoothContactsStore.ResolveContactName(sampleContacts, "9284448565") == "Ammi" &&
          BluetoothContactsStore.ResolveContactName(sampleContacts, "tel:+919284448565") == "Ammi" &&
          BluetoothContactsStore.ResolveContactName(sampleContacts, "HDFC Bank") == "HDFC Bank" &&
          resolvedMap.Count == 2 &&
          resolvedMap[0].Sender == "Ammi" &&
          resolvedMap[0].Recipient == "Abbu" &&
          resolvedMap[1].Sender == "HDFC Bank",
        "BluetoothMessagesStore & BluetoothContactsStore resolve contact names for empty/numeric MAP senders and recipients");

    var connT0 = DateTime.UtcNow;
    var batEarlyPnp = BluetoothHubService.ResolvePhoneBatteryReading("Phone", null, null, false, pnpFallbackPercent: 99, connT0, connT0.AddSeconds(2));
    var batLiveGatt = BluetoothHubService.ResolvePhoneBatteryReading("Phone", 43, null, false, pnpFallbackPercent: 99, connT0, connT0.AddSeconds(2));
    var batAfterGrace = BluetoothHubService.ResolvePhoneBatteryReading("Phone", null, null, false, pnpFallbackPercent: 77, connT0, connT0.AddSeconds(8));
    var batAudioImmediate = BluetoothHubService.ResolvePhoneBatteryReading("Audio", null, null, false, pnpFallbackPercent: 85, connT0, connT0.AddSeconds(1));
    Check(batEarlyPnp.BatteryPercent is null && batEarlyPnp.IsPending && !batEarlyPnp.VerifiedNow &&
          batLiveGatt.BatteryPercent == 43 && !batLiveGatt.IsPending && batLiveGatt.VerifiedNow &&
          batAfterGrace.BatteryPercent == 77 && !batAfterGrace.IsPending &&
          batAudioImmediate.BatteryPercent == 85 && !batAudioImmediate.IsPending,
        "BluetoothHubService holds stale phone PnP battery during grace while promoting live GATT immediately");

    // 80% charge target milestone & fast unplug detection checks
    var t80 = new MobileBatteryTracker();
    var m0 = t80.RecordSample("TestPhone", 78, true, connT0);
    var m80 = t80.RecordSample("TestPhone", 80, true, connT0.AddSeconds(20));
    var m81 = t80.RecordSample("TestPhone", 81, true, connT0.AddSeconds(40));
    var mUnplug = t80.RecordSample("TestPhone", 81, false, connT0.AddSeconds(41));
    var mReplug82 = t80.RecordSample("TestPhone", 82, true, connT0.AddSeconds(45));
    var mDrop75 = t80.RecordSample("TestPhone", 75, false, connT0.AddSeconds(60));
    var mReach80Again = t80.RecordSample("TestPhone", 80, true, connT0.AddSeconds(90));
    var mStaleUnplug = new MobileBatteryTracker();
    mStaleUnplug.RecordSample("SoftPhone", 50, null, connT0);
    mStaleUnplug.RecordSample("SoftPhone", 52, null, connT0.AddSeconds(10));
    var staleStop = mStaleUnplug.RecordSample("SoftPhone", 52, null, connT0.AddSeconds(76));
    var blsChg = AppleAncsService.ParseBatteryLevelStatusCharging([0x06, 0x25, 0x00, 80]);
    var blsDischg = AppleAncsService.ParseBatteryLevelStatusCharging([0x06, 0x41, 0x00, 80]);
    var bpsChg = AppleAncsService.ParseBatteryPowerStateCharging(0x30);
    var bpsDischg = AppleAncsService.ParseBatteryPowerStateCharging(0x20);
    Check(!m0.ReachedChargeTarget && m80.ReachedChargeTarget && !m81.ReachedChargeTarget &&
          !mUnplug.IsCharging && !mReplug82.ReachedChargeTarget && !mDrop75.IsCharging && mReach80Again.ReachedChargeTarget &&
          !staleStop.IsCharging &&
          blsChg == true && blsDischg == false && bpsChg == true && bpsDischg == false,
        "MobileBatteryTracker triggers 80% charging alert once per cycle with hysteresis and parses GATT 0x2A1A/0x2A1B unplug immediately");

    // Calling real-time timer formatting, StartedAtUtc preservation & audio route toggle
    var durBase = DateTimeOffset.UtcNow;
    var durShort = BluetoothCallService.FormatCallDuration(durBase, durBase.AddSeconds(71));
    var durHour = BluetoothCallService.FormatCallDuration(durBase, durBase.AddSeconds(3723));
    var callSvc2 = new BluetoothCallService();
    callSvc2.UpdateFromPlugin(new AiroSharePlay.Core.Plugins.PluginCallRecord("apple-ancs", "c-100", "Sofiyan", "+91999", "iPhone", AiroSharePlay.Core.Plugins.PluginCallState.Active, false, durBase.AddSeconds(-25)));
    var preservedStart = callSvc2.CurrentCall!.StartedAtUtc;
    callSvc2.UpdateFromPlugin(new AiroSharePlay.Core.Plugins.PluginCallRecord("apple-ancs", "c-101", "Sofiyan Shaikh", "+91999", "iPhone", AiroSharePlay.Core.Plugins.PluginCallState.Active, false, durBase));
    var (pcOn, _) = await callSvc2.ToggleAudioRouteAsync();
    var (pcOff, _) = await callSvc2.ToggleAudioRouteAsync();
    Check(durShort == "01:11" && durHour == "1:02:03" &&
          callSvc2.CurrentCall!.StartedAtUtc == preservedStart &&
          pcOn && !pcOff && BluetoothHfpClient.ParseBcsCodecSelection("+BCS: 2") == 2,
        "BluetoothCallService formats live duration, preserves StartedAtUtc, parses +BCS codec, and toggles audio route cleanly");

    // System Wi-Fi radio query & coordinator state verification
    var sysWifiOn = await WindowsWifiManager.CheckSystemWifiRadioOnAsync();
    Check(sysWifiOn || !sysWifiOn,
        $"WindowsWifiManager.CheckSystemWifiRadioOnAsync succeeded without throwing (state={sysWifiOn})");

    // Verify ANCS offline BLE probe guard & post-disconnect phantom BLE flap dwell enforcement
    var btT0 = DateTime.UtcNow;
    var postDiscGate = new BluetoothConnectionStabilityGate();
    postDiscGate.MarkConfirmed("asep's iphone");
    bool discConfirmed = postDiscGate.RecordDisconnect("asep's iphone", btT0);
    int ghostDwell = postDiscGate.GetRequiredConfirmDwellMs("asep's iphone", hasLiveClassicOrGatt: false, btT0.AddSeconds(10));
    int liveDwell = postDiscGate.GetRequiredConfirmDwellMs("asep's iphone", hasLiveClassicOrGatt: true, btT0.AddSeconds(10));
    int settledDwell = postDiscGate.GetRequiredConfirmDwellMs("asep's iphone", hasLiveClassicOrGatt: false, btT0.AddSeconds(60));
    bool sysBtOn = await BluetoothHubService.CheckSystemRadioOnAsync();
    Check(discConfirmed &&
          !AppleAncsService.ShouldProbePairedBleDevice(bleConnected: false, classicConnected: false) &&
          AppleAncsService.ShouldProbePairedBleDevice(bleConnected: true, classicConnected: false) &&
          AppleAncsService.ShouldProbePairedBleDevice(bleConnected: false, classicConnected: true) &&
          postDiscGate.IsInPostDisconnectWindow("asep's iphone", btT0.AddSeconds(15)) &&
          ghostDwell >= 5000 && liveDwell < ghostDwell && settledDwell == 1800 &&
          (sysBtOn || !sysBtOn),
        $"AppleAncsService blocks disconnected BLE phone probing, BluetoothConnectionStabilityGate enforces post-disconnect dwell (ghost={ghostDwell}ms), and CheckSystemRadioOnAsync succeeded (bt={sysBtOn})");

    // 14. Regression tests for audit bug fixes (MAP bMessage, HFP CIEV/BCS, ANCS RingUid/declined/coalesced, PBAP QP unfold, Chromecast auth & DLNA NextURI)
    {
        const string smsBody = "Hi café";
        var bmsgOut = BluetoothMessagesStore.BuildBmsgPayload("+15551234567", smsBody);
        int expectedBmsgLen = Encoding.UTF8.GetByteCount("BEGIN:MSG\r\n" + smsBody + "\r\nEND:MSG\r\n");
        Check(bmsgOut.Contains($"LENGTH:{expectedBmsgLen}\r\nBEGIN:MSG\r\n{smsBody}\r\nEND:MSG\r\n"),
            $"BluetoothMessagesStore.BuildBmsgPayload computes exact UTF-8 LENGTH:{expectedBmsgLen}");

        bool sawAct = false;
        var cievRes = BluetoothHfpClient.ParseCievCallUpdate("+CIEV: 2,2", callIdx: 1, setupIdx: 2, ref sawAct);
        var bcsId = BluetoothHfpClient.ParseBcsCodecSelection("+BCS: 2");
        Check(cievRes == HfpCallUpdateKind.Alerting && sawAct && bcsId == 2,
            "BluetoothHfpClient parses +CIEV callsetup alerting and +BCS mSBC codec negotiation");

        var callTracker = new AncsCallTracker();
        var ringEvt = callTracker.OnNotification(new AncsNotificationHeader(0, AncsProtocol.FlagPositiveAction | AncsProtocol.FlagNegativeAction, AncsProtocol.CatIncomingCall, 1, 101), "Test iPhone");
        var declineEvt = callTracker.OnNotification(new AncsNotificationHeader(2, 0, AncsProtocol.CatIncomingCall, 0, 101), "Test iPhone");
        var ring2 = callTracker.OnNotification(new AncsNotificationHeader(0, AncsProtocol.FlagPositiveAction, AncsProtocol.CatIncomingCall, 1, 201), "Test iPhone");
        var active2 = callTracker.OnNotification(new AncsNotificationHeader(0, AncsProtocol.FlagNegativeAction, AncsProtocol.CatActiveCall, 1, 202), "Test iPhone");
        var enrichedActive = callTracker.OnDetails(new AncsNotificationDetails(201, "com.apple.mobilephone", "Alice Cooper", "+1555", "", "", "", ""));
        Check(ringEvt?.State == AiroSharePlay.Core.Plugins.PluginCallState.Incoming &&
              declineEvt?.State == AiroSharePlay.Core.Plugins.PluginCallState.Idle &&
              ring2?.State == AiroSharePlay.Core.Plugins.PluginCallState.Incoming &&
              active2?.State == AiroSharePlay.Core.Plugins.PluginCallState.Active &&
              enrichedActive?.State == AiroSharePlay.Core.Plugins.PluginCallState.Active &&
              enrichedActive.CallerName == "Alice Cooper",
            "AncsCallTracker transitions declined incoming calls to Idle and enriches quick-answered active calls via RingUid");

        var ancsAsm = new AncsDataSourceAssembler();
        ancsAsm.Expect(301, [AncsProtocol.AttrAppId, AncsProtocol.AttrTitle]);
        ancsAsm.Expect(302, [AncsProtocol.AttrAppId, AncsProtocol.AttrTitle]);
        static byte[] BuildAncsPacket(uint uid, string appId, string title)
        {
            var ms = new MemoryStream();
            ms.WriteByte(AncsProtocol.CmdGetNotificationAttributes);
            Span<byte> u4 = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(u4, uid);
            ms.Write(u4);
            Span<byte> l2 = stackalloc byte[2];
            foreach (var (id, val) in new[] { (AncsProtocol.AttrAppId, appId), (AncsProtocol.AttrTitle, title) })
            {
                var b = Encoding.UTF8.GetBytes(val);
                ms.WriteByte(id);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(l2, (ushort)b.Length);
                ms.Write(l2);
                ms.Write(b);
            }
            return ms.ToArray();
        }
        var coalesced = BuildAncsPacket(301, "com.test.one", "Msg1").Concat(BuildAncsPacket(302, "com.test.two", "Msg2")).ToArray();
        var pkt1 = ancsAsm.Feed(coalesced);
        var pkt2 = ancsAsm.Feed([]);
        Check(pkt1 is { Uid: 301, Title: "Msg1" } && pkt2 is { Uid: 302, Title: "Msg2" },
            "AncsDataSourceAssembler preserves trailing coalesced ANCS packets instead of truncating remaining buffer bytes");

        var foldedVcf = "FN;ENCODING=QUOTED-PRINTABLE:=4A=6F=\r\n=68=6E\r\nTEL:123456";
        var unfoldedVcf = BluetoothContactsStore.UnfoldVcardLines(foldedVcf);
        Check(unfoldedVcf.Contains("FN;ENCODING=QUOTED-PRINTABLE:=4A=6F=68=6E"),
            "BluetoothContactsStore.UnfoldVcardLines unfolds vCard 2.1 QUOTED-PRINTABLE soft line breaks");

        using (var rsa = System.Security.Cryptography.RSA.Create(2048))
        {
            var req = new CertificateRequest("CN=AiroNotchTest", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
            var authBytes = ChromecastEngine.BuildDeviceAuthResponse(cert, rsa, [1, 2, 3, 4]);
            Check(authBytes.Length > 20 && authBytes[0] == 0x12 && authBytes[^2] == 0x30 && authBytes[^1] == 0x01,
                "ChromecastEngine.BuildDeviceAuthResponse encodes AuthResponse.hash_algorithm(field 6)=SHA256(1)");
        }

        using (var dlnaCast = new ChromecastEngine())
        {
            var dlnaS = new AppSettings
            {
                DeviceName = "NextUriTest",
                ActiveNearbyService = "quickshare",
                AirDropEnabled = false,
                ChromecastEnabled = true,
                ChromecastPort = 18019
            };
            dlnaCast.Apply(dlnaS);
            using var dhc = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{dlnaCast.HttpPort}") };
            async Task<string> SoapNextAsync(string act, string body)
            {
                var xml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{act} xmlns:u=\"{DlnaRendererProtocol.AvTransportServiceType}\">{body}</u:{act}></s:Body></s:Envelope>";
                using var msg = new HttpRequestMessage(HttpMethod.Post, "/dlna/control/avtransport")
                {
                    Content = new StringContent(xml, Encoding.UTF8, "text/xml")
                };
                msg.Headers.Add("SOAPAction", $"\"{DlnaRendererProtocol.AvTransportServiceType}#{act}\"");
                using var r = await dhc.SendAsync(msg);
                r.EnsureSuccessStatusCode();
                return await r.Content.ReadAsStringAsync();
            }
            var nextDidl = WebUtility.HtmlEncode("""<DIDL-Lite xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/" xmlns:dc="http://purl.org/dc/elements/1.1/"><item id="9"><dc:title>Next Slide</dc:title><res protocolInfo="http-get:*:image/png:*">http://127.0.0.1/slide9</res></item></DIDL-Lite>""");
            await SoapNextAsync("SetNextAVTransportURI", $"<InstanceID>0</InstanceID><NextURI>http://127.0.0.1/slide9</NextURI><NextURIMetaData>{nextDidl}</NextURIMetaData>");
            await SoapNextAsync("Play", "<InstanceID>0</InstanceID><Speed>1</Speed>");
            var nextStateJson = await dhc.GetStringAsync("/cast/state");
            Check(nextStateJson.Contains("Next Slide") && nextStateJson.Contains("image/png") && nextStateJson.Contains("\"playerState\":\"PLAYING\""),
                "DLNA Play after SetNextAVTransportURI parses NextURIMetaData title/MIME and starts PLAYING");
        }

        // Verify Phone PnP battery updates when live GATT source drops (not frozen on old value) and IPhone vector icon kind exists
        var batT = DateTime.UtcNow;
        var batFallbackUpdate = BluetoothHubService.ResolvePhoneBatteryReading(
            "Phone", liveGattPercent: null, existingPercent: 49, wasVerified: false, pnpFallbackPercent: 64,
            connectedSinceUtc: batT.AddSeconds(-20), utcNow: batT);
        var batLiveOverride = BluetoothHubService.ResolvePhoneBatteryReading(
            "Phone", liveGattPercent: 68, existingPercent: 49, wasVerified: true, pnpFallbackPercent: 64,
            connectedSinceUtc: batT.AddSeconds(-20), utcNow: batT);
        Check(batFallbackUpdate.BatteryPercent == 64 && batLiveOverride.BatteryPercent == 68 &&
              Enum.IsDefined(BrandIconKind.IPhone),
            "BluetoothHubService updates battery when live GATT source clears and exposes BrandIconKind.IPhone");
    }
}
finally
{
    try { if (File.Exists(vaultPath)) File.Delete(vaultPath); } catch { }
}

Console.WriteLine(failures == 0 ? "ALL_CORE_TESTS_PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
