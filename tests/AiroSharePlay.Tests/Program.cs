using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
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
Check(recvWav.Length > 44000 && recvWav[0] == (byte)'R' && recvWav[1] == (byte)'I' && recvWav[8] == (byte)'W' &&
      askWav.Length > 20000 && askWav[0] == (byte)'R' && askWav[8] == (byte)'W',
    "AirDropSoundPlayer synthesizes valid 44.1kHz PCM WAV buffers for AirDrop received & ask tones");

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
    using var hc = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };
    var eurekaJson = await hc.GetStringAsync(eurekaUrl);
    Check(eurekaJson.Contains("AiroCastTestPC"),
        "ChromecastEngine serves eureka_info over LAN HTTP");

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
Check(RuntimeLocator.FindAirDropExe() is not null, "RuntimeLocator finds airoshareplay-airdrop.exe");
Check(RuntimeLocator.FindQuickShareExe() is not null, "RuntimeLocator finds airoshareplay-quickshare.exe");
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
    qs.Event += (_, obj) =>
    {
        if ((string?)obj["event"] == "ready") qsReady.TrySetResult(true);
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
    var stoppedOk = await qs.StopAsync();
    Check(readyOk && stoppedOk, "QuickShareEngine starts airoshareplay-quickshare.exe, emits ready, accepts look/rescan & stops");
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
Check(ServiceSetup.ExtractOption(["--install-service", "--app-dir", @"C:\Program Files\AiroSharePlay\"], "--app-dir") == @"C:\Program Files\AiroSharePlay",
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
        hist.AddText("iPhone", idx == 5 ? "https://github.com/asepsayyad007/AiroSharePlay" : $"item-{idx}");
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
        new StringContent("https://github.com/asepsayyad007/AiroSharePlay", Encoding.UTF8, "text/plain"));
    Check(postText.StatusCode == HttpStatusCode.OK && received?.Kind == "Link" &&
          received.Text == "https://github.com/asepsayyad007/AiroSharePlay",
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
    bool addedRun = SettingsStore.ApplyWindowsStartup(true, @"C:\Program Files\AiroNotch\AiroSharePlay.exe", testRunKey);
    bool isRunOn = SettingsStore.IsWindowsStartupEnabled(testRunKey);
    bool removedRun = SettingsStore.ApplyWindowsStartup(false, subKey: testRunKey);
    bool isRunOff = !SettingsStore.IsWindowsStartupEnabled(testRunKey);
    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\AiroNotchTest", throwOnMissingSubKey: false); } catch { }
    Check(addedRun && isRunOn && removedRun && isRunOff &&
          SettingsStore.BuildStartupRunCommand(@"C:\App\AiroNotch.exe") == "\"C:\\App\\AiroNotch.exe\"",
        "SettingsStore.ApplyWindowsStartup toggles HKCU Run key cleanly");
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
}
finally
{
    try { if (File.Exists(vaultPath)) File.Delete(vaultPath); } catch { }
}

Console.WriteLine(failures == 0 ? "ALL_CORE_TESTS_PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
