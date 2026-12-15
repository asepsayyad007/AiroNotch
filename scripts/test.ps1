$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

& (Join-Path $PSScriptRoot 'build.ps1') -Configuration Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Running Rust AirDrop crate tests..."
$cargoBin = Join-Path $env:USERPROFILE '.cargo\bin'
if ((Test-Path $cargoBin) -and -not ($env:PATH -split ';' | Where-Object { $_ -eq $cargoBin })) {
    $env:PATH = "$cargoBin;$env:PATH"
}
$rustManifest = Join-Path $root 'src\engines\rust\Cargo.toml'
$cargoTestArgs = @('test', '--manifest-path', $rustManifest, '--locked')
if ($env:GITHUB_ACTIONS -ne 'true' -and (Test-Path (Join-Path $env:USERPROFILE '.cargo\registry\cache'))) {
    $cargoTestArgs += '--offline'
}
& cargo @cargoTestArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$airdropExe = Join-Path $root 'dist\engines\airdrop\airoshareplay-airdrop.exe'
if (-not (Test-Path $airdropExe)) {
    throw "Missing staged dist\engines\airdrop\airoshareplay-airdrop.exe"
}
Write-Host "Running native Rust AirDrop --selftest..."
& $airdropExe --selftest
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$quickShareExe = Join-Path $root 'dist\engines\quickshare\airoshareplay-quickshare.exe'
if (-not (Test-Path $quickShareExe)) {
    throw "Missing staged dist\engines\quickshare\airoshareplay-quickshare.exe"
}
Write-Host "Running native Rust Google Quick Share --selftest..."
& $quickShareExe --selftest
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Running AirPlay bridge selftest (warms bundled Python)..."
$py = Join-Path $root 'dist\python\python.exe'
if (-not (Test-Path $py)) { $py = "python" }
& $py -I -X utf8 -u (Join-Path $root 'dist\engines\airplay\airplay-bridge.py') --selftest
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Running AiroSharePlay.Tests..."
dotnet run --project (Join-Path $root 'tests\AiroSharePlay.Tests\AiroSharePlay.Tests.csproj') -c Release --no-build --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Running AiroSharePlayService self-test..."
& (Join-Path $root 'dist\AiroSharePlayService.exe') --selftest
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (-not (Test-Path (Join-Path $root 'dist\engines\airdrop\engine.py'))) {
    throw "Missing staged dist\engines\airdrop\engine.py"
}
if (-not (Test-Path (Join-Path $root 'dist\engines\scripts\airdrop-beacon.ps1'))) {
    throw "Missing staged dist\engines\scripts\airdrop-beacon.ps1"
}
foreach ($scFile in @('Send to PC.shortcut', 'Copy from PC.shortcut')) {
    if (-not (Test-Path (Join-Path $root "dist\shortcuts\$scFile"))) {
        throw "Missing staged dist\shortcuts\$scFile"
    }
}
if (Test-Path (Join-Path $root 'dist\pydeps\cryptography')) {
    & $py -I -X utf8 -c @"
import json, os, socket, ssl, struct, sys, threading, types
from http.server import BaseHTTPRequestHandler
from unittest import mock
sys.path.insert(0, r'$(Join-Path $root 'dist\pydeps')')
sys.path.insert(0, r'$(Join-Path $root 'dist\engines\airdrop')')
import engine, mdns, receiver, sender

inst = mdns.Instances('_airdrop._tcp.local')
src = 'fe80::1234'
svc_obj = mdns.Service('_airdrop._tcp.local', 'abcd1234', 'iphone.local', src, 8770, 'flags=255')
inst.feed(svc_obj.response(alive=True), src)
assert src in inst.devices(engine.PEER_SILENCE_SECONDS), 'Expected live peer in devices()'

# Test goodbye via PTR/SRV ttl=0
inst.feed(svc_obj.response(alive=False), src)
assert src not in inst.devices(engine.PEER_SILENCE_SECONDS), 'Expected immediate removal on goodbye packet'

# Re-announce then test SRV-only ttl=0 goodbye
inst.feed(svc_obj.response(alive=True), src)
pkt_srv_bye = struct.pack('!HHHHHH', 0, mdns.RESPONSE_FLAGS, 0, 1, 0, 0) + mdns._record(
    svc_obj.instance_name, mdns.TYPE_SRV, mdns.CLASS_IN | mdns.CACHE_FLUSH, 0,
    struct.pack('!HHH', 0, 0, 8770) + mdns.encode_name('iphone.local'))
inst.feed(pkt_srv_bye, src)
assert src not in inst.devices(engine.PEER_SILENCE_SECONDS), 'Expected immediate removal on SRV ttl=0 goodbye'

# Re-announce then test age_for_rescan expiry advance
inst.feed(svc_obj.response(alive=True), src)
inst.age_for_rescan(engine.PEER_SILENCE_SECONDS - 1.0)
assert len(inst.devices(engine.PEER_SILENCE_SECONDS)) == 1 and len(inst.devices(0.5)) == 0, 'Expected age_for_rescan to advance expiry'

# Tier 1 (#444): Original media capabilities v3
os.environ['NEKODROP_MEDIA_MODE'] = 'original'
caps = json.loads(receiver._media_capabilities().decode())
assert caps['Version'] == 3 and caps['SupportsAdjustmentBaseResources'] is True
assert caps['Codecs']['hvc1']['Profiles']['VTSupportedProfiles'] == [1, 2, 3, 4]
assert caps['Codecs']['hvc1']['Profiles']['VTDoViSupportedProfiles'] == ['05', '08']
assert 'public.heic' in caps['ContainerFormats']['public.heif-standard']['HeifSubtypes']
assert caps['Vendor']['com.apple']['LivePhotoFormatVersion'] == '1'
assert json.loads(receiver._media_capabilities(types.SimpleNamespace(media_mode='compatible')).decode()) == {'Version': 1}

# Tier 1 (#436): Outbound /Ask FileIcon framing
fake_jp2 = b'\x00\x00\x00\x0cjP  ' + b'\x00' * 32
body_with_icon = sender.ask_body('TestPC', [sender.Outgoing('a.jpg', 'a.jpg', 123, 0)], 'T1', file_icon=fake_jp2)
assert body_with_icon.get('FileIcon') == fake_jp2
body_too_big = sender.ask_body('TestPC', [sender.Outgoing('a.jpg', 'a.jpg', 123, 0)], 'T2', file_icon=b'x' * (sender.FILE_ICON_MAX_BYTES + 1))
assert 'FileIcon' not in body_too_big

# Tier 1 (#444): 120 s upload prep grace + immediate abandoned-ask cleanup
assert engine.UPLOAD_DUE_SECONDS == 120
events = mock.Mock()
settings = types.SimpleNamespace(ask=False, dest='.', preserve_timestamps=True)
inc = engine.Incoming(events, settings)
acc = inc.asked({'SenderComputerName': 'iPhone', 'Files': [{'FileName': 'clip.mov', 'FileSize': 4096}]}, 'fe80::1', lambda: False)
assert acc.due_timer is not None
events.say.reset_mock()
h = receiver.Handler.__new__(receiver.Handler)
h.server = types.SimpleNamespace(settings=settings, watcher=inc)
h.accepted = acc
with mock.patch.object(BaseHTTPRequestHandler, 'finish'):
    h.finish()
lost_calls = [c for c in events.say.call_args_list if c.args == ('lost',)]
assert len(lost_calls) == 1 and 'connection lost' in lost_calls[0].kwargs.get('reason', '')
inc._overdue(acc)
assert len([c for c in events.say.call_args_list if c.args == ('lost',)]) == 1
assert inc.upload_started(acc, 'tid1', 4096) is None

# Tier 1 (#446 & warmup retry): /Discover warmup retry + receive probe pause + unreachable backoff
assert engine.DISCOVER_WARMUP_RETRY_S == 0.15 and engine.UNREACHABLE_BACKOFF_SECONDS == (2, 8, 20, 60)
look_events = engine.Events(mock.MagicMock())
looking = engine.Looking(look_events, ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT), None)
looking.receiving_for = lambda: 1.5
stop = threading.Event()
looking._reconcile({'k1': ('fe80::2', 8770)}, 1, stop)
assert looking._peers['k1'].probing is False, 'Expected /Discover probes to pause while receiving'

side = [sender.Unreachable('Remote end closed connection without response'), ('My iPhone', 'iPhone16,2')]
peer = engine.Peer('fe80::3', 8770)
looking._peers['k2'] = peer
with mock.patch.object(sender, 'receiver_identity', side_effect=side):
    looking._probe('k2', peer, 1, stop)
assert peer.name == 'My iPhone' and peer.fail_count == 0, 'Expected immediate 150 ms warmup retry on RemoteDisconnected'

peer_bad = engine.Peer('fe80::4', 8770)
looking._peers['k3'] = peer_bad
with mock.patch.object(sender, 'receiver_identity', side_effect=sender.Unreachable('timed out')):
    looking._probe('k3', peer_bad, 1, stop)
    assert peer_bad.fail_count == 1
    looking._probe('k3', peer_bad, 1, stop)
    assert peer_bad.fail_count == 2

print('PASS: AirDrop engine import, mDNS goodbye/rescan, v3 capabilities, FileIcon, abandoned-ask & /Discover resilience')
"@
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

& $py -X utf8 -c @"
import socket, sys, time, urllib.request
sys.path.insert(0, r'$(Join-Path $root 'dist\engines\airplay')')
from viewer_server import ViewerServer, _read_ws_frame

stopped = []
vs = ViewerServer(static_dir=r'$(Join-Path $root 'dist\engines\airplay')', want_port=48973, on_control=lambda m: stopped.append(m))
p = vs.start()
vs.send_json({'t': 'mode', 'mirroring': True, 'name': 'iPhone'})
vs.send_json({'t': 'config', 'codec': 'avc1.42c01f', 'avcC': 'AAAA'})
vs.send_video_frame(True, b'IDR')
vs.send_video_frame(False, b'P1')

ws = socket.create_connection(('127.0.0.1', p), timeout=2)
ws.sendall(b'GET /ws HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n')
hdr = b''
while b'\r\n\r\n' not in hdr:
    hdr += ws.recv(1)
frames = [_read_ws_frame(ws)[1] for _ in range(4)]
assert frames[2] == b'\x02\x01IDR' and frames[3] == b'\x02\x00P1', frames
req = urllib.request.Request(f'http://127.0.0.1:{p}/stop', method='POST', data=b'')
opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
with opener.open(req, timeout=2) as resp:
    assert resp.status == 204
assert stopped == [{'t': 'stop'}], stopped
ws.close(); vs.stop()
print('PASS: AirPlay GOP replay + POST /stop')
"@
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Running native Rust AirDrop loopback transfer + rescan + mediaMode test..."
& $py -I -X utf8 -c @"
import base64, hashlib, json, os, queue, shutil, subprocess, tempfile, threading, time
from pathlib import Path

exe = r'$airdropExe'
work = Path(tempfile.mkdtemp(prefix='asp-rust-loopback-'))
inbox, outbox = work / 'inbox', work / 'outbox'
inbox.mkdir(); outbox.mkdir()
small = outbox / 'hello.txt'
small.write_text('airoshareplay rust loopback\n', encoding='utf-8')
big = outbox / '猫 测试 file.bin'
big.write_bytes(os.urandom(1024 * 1024))
icon = base64.b64encode(b'\xff\xd8\xff\xe0' + os.urandom(1500)).decode()

class Proc:
    def __init__(self, role, args):
        self.role = role
        self.events = queue.Queue()
        self.log = work / f'{role}.log'
        self.log_f = open(self.log, 'wb')
        self.p = subprocess.Popen([exe, *args], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=self.log_f, cwd=work)
        threading.Thread(target=self._read, daemon=True).start()
    def _read(self):
        for raw in self.p.stdout:
            s = raw.decode('utf-8', 'replace').strip()
            if s:
                self.events.put(json.loads(s))
    def do(self, **kw):
        self.p.stdin.write((json.dumps(kw, ensure_ascii=False) + '\n').encode('utf-8'))
        self.p.stdin.flush()
    def wait(self, want, what):
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            try:
                e = self.events.get(timeout=0.5)
            except queue.Empty:
                if self.p.poll() is not None:
                    raise SystemExit(f'{self.role} exited {self.p.returncode} waiting for {what}')
                continue
            if e.get('event') == 'fatal':
                raise SystemExit(f'{self.role} fatal: {e}')
            if want(e):
                return e
        raise SystemExit(f'{self.role}: timeout waiting for {what}')
    def stop(self):
        try:
            self.do(do='quit')
            self.p.wait(5)
        except Exception:
            self.p.kill()
        try:
            self.log_f.close()
        except Exception:
            pass

rx = Proc('receiver', ['--loopback', '--take-all', '--name', 'Loopback Receiver', '--port', '18775', '--outdir', str(inbox), '--keys', str(work / 'keys-r')])
tx = None
ok = False
try:
    r = rx.wait(lambda e: e.get('event') == 'ready', 'ready')
    assert r.get('protocol') == 1 and r.get('mediaMode') in ('compatible', 'original'), r
    rx.do(do='set', mediaMode='compatible')
    s1 = rx.wait(lambda e: e.get('event') == 'settings', 'settings compatible')
    assert s1.get('mediaMode') == 'compatible', s1
    rx.do(do='set', mediaMode='original')
    s2 = rx.wait(lambda e: e.get('event') == 'settings', 'settings original')
    assert s2.get('mediaMode') == 'original', s2
    rx.wait(lambda e: e.get('event') == 'receiving' and e.get('on'), 'receiving on')

    tx = Proc('sender', ['--loopback', '--name', 'Loopback Sender', '--port', '18776', '--peer', '[::1]:18775', '--outdir', str(outbox), '--keys', str(work / 'keys-s')])
    tx.wait(lambda e: e.get('event') == 'ready', 'sender ready')
    tx.do(do='look', on=True)
    tx.do(do='rescan')
    peer = tx.wait(lambda e: e.get('event') == 'peer', 'peer')
    assert peer.get('name') == 'Loopback Receiver', peer

    for i, (f, extra) in enumerate([(small, {}), (big, {'icon': icon})], 1):
        tx.do(do='send', id=f't{i}', peer=peer['id'], files=[str(f)], **extra)
        tx.wait(lambda e, i=i: e.get('event') == 'send' and e.get('id') == f't{i}' and e.get('state') == 'sent', f't{i} sent')
        stored = rx.wait(lambda e: e.get('event') == 'stored', 'stored')
        got = Path(stored['folder']) / stored['names'][0]
        assert hashlib.sha256(got.read_bytes()).hexdigest() == hashlib.sha256(f.read_bytes()).hexdigest()

    tx.do(do='send', id='t3', peer=peer['id'], urls=['https://example.com/airoshareplay'])
    tx.wait(lambda e: e.get('event') == 'send' and e.get('id') == 't3' and e.get('state') == 'sent', 'link sent')
    ok = True
    print('PASS: Native Rust AirDrop loopback (file, non-ASCII+icon, link, rescan, mediaMode)')
finally:
    for p in (tx, rx):
        if p:
            p.stop()
    if ok:
        shutil.rmtree(work, ignore_errors=True)
"@
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Running AiroSharePlay UI self-test..."
& (Join-Path $root 'dist\AiroSharePlay.exe') --ui-selftest 2>&1 | Write-Output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "ALL_AIROSHAREPLAY_TESTS_OK"
