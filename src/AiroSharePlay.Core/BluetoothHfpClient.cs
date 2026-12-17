using System.IO;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;

namespace AiroSharePlay.Core;

public enum HfpCallUpdateKind
{
    Active,
    Ended,
    Alerting,
    InBandRingtoneMuted,
    InBandRingtoneActive,
}

/// <summary>
/// Direct Bluetooth Hands-Free Profile (HFP 0x111F) AT-command dialer and persistent SLC session.
/// Completes full HFP 1.7 SLC initialization (BRSF, CIND, CMER, CHLD=?, CLIP=1) and keeps the
/// RFCOMM session open during active/outgoing calls so ATD dialing, +CIEV state, and AT+CHUP work reliably.
/// </summary>
public static class BluetoothHfpClient
{
    static readonly Guid HfpAgUuid = new("0000111f-0000-1000-8000-00805f9b34fb");
    static readonly object SessionGate = new();
    static readonly SemaphoreSlim DialOpLock = new(1, 1);
    static StreamSocket? _activeSocket;
    static Stream? _activeOut;
    static CancellationTokenSource? _sessionCts;

    public static async Task<(bool Ok, string Message)> DialAsync(
        ulong btAddress,
        string number,
        Action<HfpCallUpdateKind>? onCallUpdate = null,
        CancellationToken ct = default)
    {
        var clean = BluetoothCallService.SanitizePhoneNumber(number);
        if (string.IsNullOrEmpty(clean))
            return (false, "Invalid phone number");
        if (btAddress == 0)
            return (false, "No Bluetooth phone address available — tap Repair in Bluetooth");

        await DialOpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CloseActiveSession();
            return await StartPersistentCallSessionAsync(btAddress, $"ATD{clean};", onCallUpdate, ct).ConfigureAwait(false);
        }
        finally
        {
            DialOpLock.Release();
        }
    }

    public static async Task<bool> AnswerAsync(ulong btAddress, CancellationToken ct = default)
    {
        if (await TrySendOnActiveSessionAsync("ATA\r", ct).ConfigureAwait(false))
            return true;
        if (btAddress == 0) return false;
        var (ok, _) = await SendOneShotCommandAsync(btAddress, "ATA", ct).ConfigureAwait(false);
        return ok;
    }

    public static async Task<bool> HangupAsync(ulong btAddress, CancellationToken ct = default)
    {
        if (await TrySendOnActiveSessionAsync("AT+CHUP\r", ct).ConfigureAwait(false))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(90).ConfigureAwait(false);
                CloseActiveSession();
            });
            return true;
        }
        if (btAddress == 0) return false;
        var (ok, _) = await SendOneShotCommandAsync(btAddress, "AT+CHUP", ct).ConfigureAwait(false);
        CloseActiveSession();
        return ok;
    }

    public static void CloseActiveSession()
    {
        CancellationTokenSource? cts;
        StreamSocket? sock;
        lock (SessionGate)
        {
            cts = _sessionCts;
            _sessionCts = null;
            sock = _activeSocket;
            _activeSocket = null;
            _activeOut = null;
        }
        try { cts?.Cancel(); cts?.Dispose(); } catch { }
        try { sock?.Dispose(); } catch { }
    }

    static async Task<bool> TrySendOnActiveSessionAsync(string cmd, CancellationToken ct)
    {
        Stream? os;
        lock (SessionGate) os = _activeOut;
        if (os is null) return false;
        try
        {
            var bytes = Encoding.ASCII.GetBytes(cmd);
            await os.WriteAsync(bytes, ct).ConfigureAwait(false);
            await os.FlushAsync(ct).ConfigureAwait(false);
            AppLogger.Write("hfp", $"TX active: {cmd.Trim()}");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Write("hfp", $"TX active failed: {ex.Message}");
            return false;
        }
    }

    static async Task<(StreamSocket? Socket, string Error, string CindMap)> OpenAndInitSlcAsync(
        ulong btAddress,
        CancellationToken ct,
        bool fastOneShot = false)
    {
        using var dev = await BluetoothDevice.FromBluetoothAddressAsync(btAddress).AsTask(ct).ConfigureAwait(false);
        if (dev is null)
            return (null, "Bluetooth phone unavailable", "");

        var res = await dev.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(HfpAgUuid), BluetoothCacheMode.Cached)
            .AsTask(ct).ConfigureAwait(false);
        if (res.Services.Count == 0)
            res = await dev.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(HfpAgUuid), BluetoothCacheMode.Uncached)
                .AsTask(ct).ConfigureAwait(false);
        var svc = res.Services.FirstOrDefault();
        if (svc is null)
            return (null, "Phone Hands-Free calling profile unavailable — tap Repair", "");

        var sock = await ConnectWithFallbackAsync(svc, ct).ConfigureAwait(false);
        if (sock is null)
            return (null, "Could not open Bluetooth call channel — tap Repair", "");

        try
        {
            var inStream = sock.InputStream.AsStreamForRead();
            var outStream = sock.OutputStream.AsStreamForWrite();

            // Complete HFP 1.7 SLC initialization (BRSF, BAC, CIND=?, CIND?, CMER, CHLD=?, CLIP=1)
            await SendAtAndDrainAsync(outStream, inStream, "AT+BRSF=151\r", 260, ct).ConfigureAwait(false);
            await SendAtAndDrainAsync(outStream, inStream, "AT+BAC=1,2\r", 200, ct).ConfigureAwait(false);
            var cindMap = await SendAtAndDrainAsync(outStream, inStream, "AT+CIND=?\r", 260, ct).ConfigureAwait(false);
            await SendAtAndDrainAsync(outStream, inStream, "AT+CIND?\r", 220, ct).ConfigureAwait(false);
            await SendAtAndDrainAsync(outStream, inStream, "AT+CMER=3,0,0,1\r", 220, ct).ConfigureAwait(false);
            if (!fastOneShot)
            {
                await SendAtAndDrainAsync(outStream, inStream, "AT+CHLD=?\r", 200, ct).ConfigureAwait(false);
                await SendAtAndDrainAsync(outStream, inStream, "AT+CLIP=1\r", 180, ct).ConfigureAwait(false);
            }
            return (sock, "", cindMap);
        }
        catch
        {
            try { sock.Dispose(); } catch { }
            throw;
        }
    }

    static async Task<(bool Ok, string Message)> StartPersistentCallSessionAsync(
        ulong btAddress,
        string primaryCmd,
        Action<HfpCallUpdateKind>? onCallUpdate,
        CancellationToken ct)
    {
        try
        {
            var (sock, err, cindMap) = await OpenAndInitSlcAsync(btAddress, ct).ConfigureAwait(false);
            if (sock is null)
            {
                AppLogger.Write("hfp", $"Open SLC failed: {err}");
                return (false, err);
            }

            var inStream = sock.InputStream.AsStreamForRead();
            var outStream = sock.OutputStream.AsStreamForWrite();

            bool sawActiveOrSetup = false;
            var (callIdx, callSetupIdx) = ParseCindIndices(cindMap);
            var reply = await SendAtAndDrainAsync(outStream, inStream, $"{primaryCmd}\r", 2200, ct).ConfigureAwait(false);
            AppLogger.Write("hfp", $"Dial {primaryCmd} reply={reply.Replace("\r", " ").Replace("\n", " ").Trim()}");

            bool error = reply.Contains("ERROR", StringComparison.OrdinalIgnoreCase);
            if (error)
            {
                try { sock.Dispose(); } catch { }
                return (false, $"Phone rejected call ({reply.Trim()})");
            }

            foreach (var rLine in reply.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var preBcs = ParseBcsCodecSelection(rLine);
                if (preBcs is int preCodec)
                {
                    var bcsCmd = Encoding.ASCII.GetBytes($"AT+BCS={preCodec}\r");
                    await outStream.WriteAsync(bcsCmd, ct).ConfigureAwait(false);
                    await outStream.FlushAsync(ct).ConfigureAwait(false);
                }
                var preUpd = ParseCievCallUpdate(rLine, callIdx, callSetupIdx, ref sawActiveOrSetup);
                if (preUpd is { } preKind)
                    onCallUpdate?.Invoke(preKind);
            }

            var cts = new CancellationTokenSource();
            lock (SessionGate)
            {
                _activeSocket = sock;
                _activeOut = outStream;
                _sessionCts = cts;
            }

            // Keep SLC socket open and listen for live +CIEV call state changes while the call runs
            _ = Task.Run(async () =>
            {
                var buf = new byte[512];
                var sb = new StringBuilder();
                try
                {
                    while (!cts.Token.IsCancellationRequested)
                    {
                        int n = await inStream.ReadAsync(buf, cts.Token).ConfigureAwait(false);
                        if (n <= 0) break;
                        var chunk = Encoding.ASCII.GetString(buf, 0, n);
                        AppLogger.Write("hfp", $"RX: {chunk.Replace("\r", " ").Replace("\n", " ").Trim()}");
                        sb.Append(chunk);
                        var accumulated = sb.ToString();
                        bool endsLine = chunk.EndsWith('\n') || chunk.EndsWith('\r');
                        var lines = accumulated.Split(['\r', '\n'], StringSplitOptions.None);
                        sb.Clear();
                        if (!endsLine)
                            sb.Append(lines[^1]);
                        int limit = endsLine ? lines.Length : lines.Length - 1;
                        bool ended = false;
                        for (int i = 0; i < limit; i++)
                        {
                            var line = lines[i].Trim();
                            if (line.Length == 0) continue;
                            if (line.Contains("NO CARRIER", StringComparison.OrdinalIgnoreCase) ||
                                line.Contains("BUSY", StringComparison.OrdinalIgnoreCase))
                            {
                                onCallUpdate?.Invoke(HfpCallUpdateKind.Ended);
                                ended = true;
                                break;
                            }
                            var bcsId = ParseBcsCodecSelection(line);
                            if (bcsId is int codec)
                            {
                                _ = TrySendOnActiveSessionAsync($"AT+BCS={codec}\r", CancellationToken.None);
                            }
                            var bsir = ParseBsirInBandRingtone(line);
                            if (bsir is bool inBand)
                            {
                                onCallUpdate?.Invoke(inBand
                                    ? HfpCallUpdateKind.InBandRingtoneActive
                                    : HfpCallUpdateKind.InBandRingtoneMuted);
                            }
                            var upd = ParseCievCallUpdate(line, callIdx, callSetupIdx, ref sawActiveOrSetup);
                            if (upd is { } kind)
                            {
                                onCallUpdate?.Invoke(kind);
                                if (kind == HfpCallUpdateKind.Ended)
                                    cts.Cancel();
                            }
                        }
                        if (ended) break;
                    }
                }
                catch { }
                finally
                {
                    bool wasCurrent;
                    lock (SessionGate) wasCurrent = ReferenceEquals(_activeSocket, sock);
                    if (wasCurrent) CloseActiveSession();
                }
            }, cts.Token);

            return (true, $"Dialing over Bluetooth");
        }
        catch (Exception ex)
        {
            AppLogger.Write("hfp", $"Call session failed: {ex.Message}");
            return (false, $"Bluetooth call failed: {ex.Message}");
        }
    }

    static async Task<(bool Ok, string Message)> SendOneShotCommandAsync(ulong btAddress, string primaryCmd, CancellationToken ct, bool handleBcsCodec = false)
    {
        try
        {
            var (sock, err, _) = await OpenAndInitSlcAsync(btAddress, ct, fastOneShot: true).ConfigureAwait(false);
            if (sock is null) return (false, err);
            using var owned = sock;
            using var inStream = sock.InputStream.AsStreamForRead();
            using var outStream = sock.OutputStream.AsStreamForWrite();
            var reply = await SendAtAndDrainAsync(outStream, inStream, $"{primaryCmd}\r", handleBcsCodec ? 1400 : 900, ct).ConfigureAwait(false);
            if (reply.Contains("ERROR", StringComparison.OrdinalIgnoreCase))
                return (false, reply.Trim());

            if (handleBcsCodec)
            {
                int? codec = ParseBcsCodecSelection(reply);
                if (codec is null)
                {
                    var extra = await DrainUnsolicitedAsync(inStream, 900, ct).ConfigureAwait(false);
                    codec = ParseBcsCodecSelection(extra);
                }
                if (codec is int id)
                {
                    await SendAtAndDrainAsync(outStream, inStream, $"AT+BCS={id}\r", 700, ct).ConfigureAwait(false);
                    await Task.Delay(250, ct).ConfigureAwait(false);
                }
            }
            return (true, $"Sent {primaryCmd}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    static async Task<string> DrainUnsolicitedAsync(Stream inStream, int waitMs, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new byte[256];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(waitMs);
        try
        {
            while (!cts.IsCancellationRequested)
            {
                int n = await inStream.ReadAsync(buf, cts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                if (sb.ToString().Contains("+BCS:", StringComparison.OrdinalIgnoreCase)) break;
            }
        }
        catch (OperationCanceledException) { }
        return sb.ToString();
    }

    public static (int CallIdx, int CallSetupIdx) ParseCindIndices(string cindResponse)
    {
        int callIdx = 2;
        int setupIdx = 3;
        if (string.IsNullOrWhiteSpace(cindResponse)) return (callIdx, setupIdx);
        var matches = System.Text.RegularExpressions.Regex.Matches(cindResponse, @"\(""([^""]+)""");
        for (int i = 0; i < matches.Count; i++)
        {
            var name = matches[i].Groups[1].Value;
            if (string.Equals(name, "call", StringComparison.OrdinalIgnoreCase)) callIdx = i + 1;
            else if (string.Equals(name, "callsetup", StringComparison.OrdinalIgnoreCase)) setupIdx = i + 1;
        }
        return (callIdx, setupIdx);
    }

    public static HfpCallUpdateKind? ParseCievCallUpdate(string line, int callIdx, int setupIdx, ref bool sawActivity)
    {
        var m = System.Text.RegularExpressions.Regex.Match(line, @"\+CIEV:\s*(\d+)\s*,\s*(\d+)");
        if (!m.Success) return null;
        int idx = int.Parse(m.Groups[1].Value);
        int val = int.Parse(m.Groups[2].Value);
        if (idx == callIdx)
        {
            if (val == 1) { sawActivity = true; return HfpCallUpdateKind.Active; }
            if (val == 0 && sawActivity) return HfpCallUpdateKind.Ended;
        }
        else if (idx == setupIdx)
        {
            if (val is 2 or 3) { sawActivity = true; return HfpCallUpdateKind.Alerting; }
            if (val == 0 && sawActivity) return null; // wait for call=1 or NO CARRIER
        }
        return null;
    }

    public static async Task<(bool Ok, string Message)> TransferAudioToPcAsync(ulong btAddress, CancellationToken ct = default)
    {
        if (await TrySendOnActiveSessionAsync("AT+BCC\r", ct).ConfigureAwait(false))
            return (true, "Requested PC speaker + mic audio via HFP");
        if (btAddress == 0)
            return (false, "No Bluetooth phone address available");
        var (ok, msg) = await SendOneShotCommandAsync(btAddress, "AT+BCC", ct, handleBcsCodec: true).ConfigureAwait(false);
        return (ok, ok ? "Requested PC speaker + mic audio via HFP" : msg);
    }

    public static async Task<bool> TransferAudioToPhoneAsync(bool keepActiveDialSession, ulong btAddress, CancellationToken ct = default)
    {
        if (btAddress != 0 && keepActiveDialSession)
        {
            await TrySendOnActiveSessionAsync("AT+NREC=1\r", ct).ConfigureAwait(false);
            return true;
        }
        CloseActiveSession();
        return true;
    }

    public static int? ParseBcsCodecSelection(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(line, @"\+BCS:\s*(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out int id) ? id : null;
    }

    public static bool? ParseBsirInBandRingtone(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(line, @"\+BSIR:\s*([01])");
        if (!m.Success) return null;
        return m.Groups[1].Value == "1";
    }

    static async Task<StreamSocket?> ConnectWithFallbackAsync(RfcommDeviceService svc, CancellationToken ct)
    {
        foreach (var level in new[]
        {
            svc.ProtectionLevel,
            SocketProtectionLevel.BluetoothEncryptionWithAuthentication,
            SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication,
            SocketProtectionLevel.PlainSocket,
        }.Distinct())
        {
            var sock = new StreamSocket();
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(TimeSpan.FromSeconds(5));
                await sock.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName, level).AsTask(t.Token).ConfigureAwait(false);
                return sock;
            }
            catch
            {
                sock.Dispose();
            }
        }
        return null;
    }

    static async Task<string> SendAtAndDrainAsync(Stream outStream, Stream inStream, string cmd, int waitMs, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes(cmd);
        await outStream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await outStream.FlushAsync(ct).ConfigureAwait(false);

        var sb = new StringBuilder();
        var buf = new byte[256];
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(waitMs);
        try
        {
            while (!readCts.IsCancellationRequested)
            {
                int n = await inStream.ReadAsync(buf, readCts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                var text = sb.ToString();
                if (text.Contains("OK\r", StringComparison.Ordinal) ||
                    text.Contains("\r\nOK", StringComparison.Ordinal) ||
                    text.Contains("\nOK", StringComparison.Ordinal) ||
                    text.TrimEnd().EndsWith("OK", StringComparison.Ordinal) ||
                    text.Contains("ERROR", StringComparison.Ordinal))
                    break;
            }
        }
        catch (OperationCanceledException) { }
        return sb.ToString();
    }
}
