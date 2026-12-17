using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Xml.Linq;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;

namespace AiroSharePlay.Core;

public sealed record BluetoothMessageItem(
    string Id,
    string Sender,
    string Recipient,
    string Body,
    bool IsOutgoing,
    string SourceApp,
    string TimestampText,
    bool IsUnread = false);

/// <summary>
/// Manages instant Bluetooth messages (via ANCS live notifications and Bluetooth MAP 0x1132
/// inbox listing + outbox BMSG push) so messages can be read instantly and sent from PC.
/// </summary>
public sealed class BluetoothMessagesStore
{
    static readonly Guid MapMasUuid = new("00001132-0000-1000-8000-00805f9b34fb");
    static readonly byte[] MapTargetUuid =
    [
        0xBB, 0x58, 0x2B, 0x40, 0x42, 0x0C, 0x11, 0xDB,
        0xB0, 0xDE, 0x08, 0x00, 0x20, 0x0C, 0x9A, 0x66,
    ];

    readonly object _gate = new();
    readonly List<BluetoothMessageItem> _messages = [];
    readonly HashSet<string> _acknowledgedIds = new(StringComparer.Ordinal);
    string _status = "Instant messages ready";
    bool _permissionNeeded;

    public event Action? Changed;

    public IReadOnlyList<BluetoothMessageItem> Messages
    {
        get { lock (_gate) return _messages.ToArray(); }
    }

    public int UnreadCount
    {
        get { lock (_gate) return _messages.Count(m => m.IsUnread && !m.IsOutgoing); }
    }

    public string StatusText
    {
        get { lock (_gate) return _status; }
    }

    public bool PermissionNeeded
    {
        get { lock (_gate) return _permissionNeeded; }
    }

    public void AddIncomingFromNotification(string sender, string body, string sourceApp, string? stableId = null, bool markUnread = true)
    {
        if (string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(sender)) return;
        var id = !string.IsNullOrWhiteSpace(stableId) ? stableId! : Guid.NewGuid().ToString("N")[..10];
        bool shouldUnread;
        lock (_gate)
        {
            if (_messages.Any(m => m.Id == id)) return;
            shouldUnread = markUnread && !_acknowledgedIds.Contains(id);
        }
        var item = new BluetoothMessageItem(
            Id: id,
            Sender: string.IsNullOrWhiteSpace(sender) ? sourceApp : sender.Trim(),
            Recipient: "",
            Body: string.IsNullOrWhiteSpace(body) ? "(No preview)" : body.Trim(),
            IsOutgoing: false,
            SourceApp: string.IsNullOrWhiteSpace(sourceApp) ? "Messages" : sourceApp,
            TimestampText: DateTime.Now.ToString("t"),
            IsUnread: shouldUnread);

        lock (_gate)
        {
            _messages.Insert(0, item);
            if (_messages.Count > 30) _messages.RemoveRange(30, _messages.Count - 30);
            _status = $"New message from {item.Sender}";
        }
        Changed?.Invoke();
    }

    public void MarkAllRead()
    {
        bool changed = false;
        lock (_gate)
        {
            for (int i = 0; i < _messages.Count; i++)
            {
                var m = _messages[i];
                _acknowledgedIds.Add(m.Id);
                if (m.IsUnread)
                {
                    _messages[i] = m with { IsUnread = false };
                    changed = true;
                }
            }
        }
        if (changed) Changed?.Invoke();
    }

    public void RemoveById(string id)
    {
        bool changed;
        lock (_gate)
        {
            _acknowledgedIds.Add(id);
            changed = _messages.RemoveAll(m => m.Id == id) > 0;
        }
        if (changed) Changed?.Invoke();
    }

    public Task<(bool Ok, string Message)> SyncInboxAsync(ulong btAddr, CancellationToken ct = default)
        => SyncInboxAsync(btAddr, null, ct);

    public async Task<(bool Ok, string Message)> SyncInboxAsync(
        ulong btAddr,
        IReadOnlyList<BluetoothContactItem>? knownContacts,
        CancellationToken ct = default)
    {
        if (btAddr == 0) return (false, "Connect a phone over Bluetooth to sync messages");
        try
        {
            var xml = await FetchInboxListingXmlAsync(btAddr, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(xml))
            {
                lock (_gate)
                {
                    _permissionNeeded = true;
                    _status = "Enable Show Notifications / Message Access on phone, then tap Repair";
                }
                Changed?.Invoke();
                return (false, _status);
            }

            var parsed = ParseMapListingXml(xml, knownContacts);
            lock (_gate)
            {
                _permissionNeeded = false;
                foreach (var m in parsed)
                {
                    var item = _acknowledgedIds.Contains(m.Id) ? m with { IsUnread = false } : m;
                    int idx = _messages.FindIndex(x => x.Id == item.Id);
                    if (idx < 0)
                    {
                        _messages.Add(item);
                    }
                    else
                    {
                        var cur = _messages[idx];
                        bool nextUnread = _acknowledgedIds.Contains(item.Id) ? cur.IsUnread : item.IsUnread;
                        if (cur.IsUnread != nextUnread ||
                            !string.Equals(cur.Sender, item.Sender, StringComparison.Ordinal) ||
                            !string.Equals(cur.Recipient, item.Recipient, StringComparison.Ordinal))
                        {
                            _messages[idx] = cur with
                            {
                                Sender = item.Sender,
                                Recipient = item.Recipient,
                                IsUnread = nextUnread,
                            };
                        }
                    }
                }
                var maxMessages = Math.Max(30, parsed.Count + 12);
                if (_messages.Count > maxMessages) _messages.RemoveRange(maxMessages, _messages.Count - maxMessages);
                var unread = _messages.Count(m => m.IsUnread && !m.IsOutgoing);
                _status = parsed.Count > 0
                    ? (unread > 0 ? $"Synced {parsed.Count} message(s) · {unread} unread" : $"Synced {parsed.Count} message(s)")
                    : "Connected to phone messages";
            }
            Changed?.Invoke();
            return (true, _status);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _permissionNeeded = true;
                _status = $"Messages sync failed: {ex.Message}";
            }
            Changed?.Invoke();
            return (false, _status);
        }
    }

    public async Task<(bool Ok, string Message)> SendSmsAsync(ulong btAddr, string recipient, string body, CancellationToken ct = default)
    {
        var cleanNum = BluetoothCallService.SanitizePhoneNumber(recipient);
        var cleanBody = body?.Trim() ?? "";
        if (string.IsNullOrEmpty(cleanNum) || string.IsNullOrEmpty(cleanBody))
            return (false, "Enter recipient number and message");
        if (btAddr == 0)
            return (false, "No Bluetooth phone connected");

        var sentItem = new BluetoothMessageItem(
            Id: Guid.NewGuid().ToString("N")[..10],
            Sender: "You",
            Recipient: cleanNum,
            Body: cleanBody,
            IsOutgoing: true,
            SourceApp: "SMS",
            TimestampText: DateTime.Now.ToString("t"));

        var (ok, msg) = await PushOutboxBmsgAsync(btAddr, cleanNum, cleanBody, ct).ConfigureAwait(false);
        lock (_gate)
        {
            _status = msg;
            _permissionNeeded = !ok;
            if (ok)
            {
                _messages.Insert(0, sentItem);
                if (_messages.Count > 50) _messages.RemoveRange(50, _messages.Count - 50);
            }
        }
        Changed?.Invoke();
        return (ok, msg);
    }

    public void ClearMessages()
    {
        lock (_gate)
        {
            _messages.Clear();
            _status = "Messages cleared";
        }
        Changed?.Invoke();
    }

    public static string BuildBmsgPayload(string recipientPhone, string body)
    {
        var utf8Len = Encoding.UTF8.GetByteCount(body + "\r\n");
        return
            "BEGIN:BMSG\r\n" +
            "VERSION:1.0\r\n" +
            "STATUS:READ\r\n" +
            "TYPE:SMS_GSM\r\n" +
            "FOLDER:telecom/msg/outbox\r\n" +
            "BEGIN:BENV\r\n" +
            "BEGIN:VCARD\r\n" +
            "VERSION:2.1\r\n" +
            $"N:{recipientPhone}\r\n" +
            $"TEL:{recipientPhone}\r\n" +
            "END:VCARD\r\n" +
            "BEGIN:BBODY\r\n" +
            "CHARSET:UTF-8\r\n" +
            $"LENGTH:{utf8Len + 20}\r\n" +
            "BEGIN:MSG\r\n" +
            body + "\r\n" +
            "END:MSG\r\n" +
            "END:BBODY\r\n" +
            "END:BENV\r\n" +
            "END:BMSG\r\n";
    }

    public static List<BluetoothMessageItem> ParseMapListingXml(string xml, IReadOnlyList<BluetoothContactItem>? knownContacts = null)
    {
        var list = new List<BluetoothMessageItem>();
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var el in doc.Descendants().Where(e => e.Name.LocalName.Equals("msg", StringComparison.OrdinalIgnoreCase)))
            {
                var handle = (string?)el.Attribute("handle") ?? Guid.NewGuid().ToString("N")[..8];
                var subject = (string?)el.Attribute("subject") ?? "";
                var rawName = NormalizeMapAddressing((string?)el.Attribute("sender_name"));
                var rawAddr = NormalizeMapAddressing((string?)el.Attribute("sender_addressing"));
                var rawSender = !string.IsNullOrEmpty(rawName) ? rawName
                    : !string.IsNullOrEmpty(rawAddr) ? rawAddr
                    : "Phone";
                var sender = knownContacts is { Count: > 0 }
                    ? BluetoothContactsStore.ResolveContactName(knownContacts, rawSender)
                    : rawSender;
                // If MAP gave a numeric sender_name or generic "Phone" while sender_addressing resolves to a saved contact, prefer the contact name.
                if (knownContacts is { Count: > 0 } && !string.IsNullOrEmpty(rawAddr) &&
                    (string.Equals(sender, rawName, StringComparison.Ordinal) &&
                     string.Equals(rawName, "Phone", StringComparison.OrdinalIgnoreCase)))
                {
                    var fromAddr = BluetoothContactsStore.ResolveContactName(knownContacts, rawAddr);
                    if (!string.IsNullOrWhiteSpace(fromAddr))
                        sender = fromAddr;
                }

                var rawRecipient = NormalizeMapAddressing((string?)el.Attribute("recipient_addressing"));
                var recipient = knownContacts is { Count: > 0 } && !string.IsNullOrEmpty(rawRecipient)
                    ? BluetoothContactsStore.ResolveContactName(knownContacts, rawRecipient)
                    : rawRecipient;
                var dt = (string?)el.Attribute("datetime") ?? "";
                var ts = dt.Length >= 15 ? $"{dt[9..11]}:{dt[11..13]}" : DateTime.Now.ToString("t");
                var readAttr = ((string?)el.Attribute("read") ?? "").Trim();
                bool isUnread = string.Equals(readAttr, "no", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(readAttr, "false", StringComparison.OrdinalIgnoreCase);
                if (isUnread && dt.Length >= 8 &&
                    DateTime.TryParseExact(dt[..8], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var msgDay) &&
                    msgDay.Date < DateTime.Today.AddDays(-2))
                {
                    isUnread = false;
                }
                list.Add(new BluetoothMessageItem($"map-{handle}", sender, recipient, subject, false, "SMS", ts, isUnread));
            }
        }
        catch { }
        return list;
    }

    static string NormalizeMapAddressing(string? raw)
    {
        var clean = BluetoothContactsStore.StripDirectionalControls(raw);
        if (clean.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
            clean = clean[4..].Trim();
        return clean;
    }

    static async Task<StreamSocket?> ConnectMapAsync(ulong btAddr, CancellationToken ct)
    {
        using var dev = await BluetoothDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
        if (dev is null) return null;
        var res = await dev.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(MapMasUuid), BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        var svc = res.Services.FirstOrDefault();
        if (svc is null) return null;
        try { await svc.RequestAccessAsync().AsTask(ct).ConfigureAwait(false); } catch { }

        foreach (var level in new[]
        {
            svc.ProtectionLevel,
            SocketProtectionLevel.BluetoothEncryptionWithAuthentication,
            SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication,
        }.Distinct())
        {
            var sock = new StreamSocket();
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(TimeSpan.FromSeconds(6));
                await sock.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName, level).AsTask(t.Token).ConfigureAwait(false);
                return sock;
            }
            catch { sock.Dispose(); }
        }
        return null;
    }

    static async Task<string?> FetchInboxListingXmlAsync(ulong btAddr, CancellationToken ct)
    {
        using var sock = await ConnectMapAsync(btAddr, ct).ConfigureAwait(false);
        if (sock is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var cancelClose = timeout.Token.Register(() => { try { sock.Dispose(); } catch { } });
        using var inStream = sock.InputStream.AsStreamForRead();
        using var outStream = sock.OutputStream.AsStreamForWrite();

        var conn = BuildObexConnect();
        await outStream.WriteAsync(conn, timeout.Token).ConfigureAwait(false);
        await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
        var connResp = await ReadObexPacketAsync(inStream, timeout.Token).ConfigureAwait(false);
        if (connResp is null || connResp[0] != 0xA0)
        {
            AppLogger.Write("map", $"MAP OBEX CONNECT rejected: 0x{(connResp is { Length: > 0 } ? connResp[0].ToString("X2") : "none")}");
            return null;
        }
        uint? cid = ExtractConnectionId(connResp);

        if (!await SetPathAsync(outStream, inStream, cid, "telecom", timeout.Token).ConfigureAwait(false) ||
            !await SetPathAsync(outStream, inStream, cid, "msg", timeout.Token).ConfigureAwait(false))
        {
            AppLogger.Write("map", "MAP SETPATH telecom/msg failed");
            return null;
        }

        var body = new MemoryStream();
        var get = BuildObexGetListing(cid, "inbox");
        await outStream.WriteAsync(get, timeout.Token).ConfigureAwait(false);
        await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
        while (!timeout.Token.IsCancellationRequested)
        {
            var resp = await ReadObexPacketAsync(inStream, timeout.Token).ConfigureAwait(false);
            if (resp is null || resp.Length < 3) break;
            AppendObexBody(resp, body);
            if (resp[0] == 0x90)
            {
                var next = BuildObexContinueGet(cid);
                await outStream.WriteAsync(next, timeout.Token).ConfigureAwait(false);
                await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
            else break;
        }
        AppLogger.Write("map", $"MAP inbox listing {body.Length} bytes");
        return body.Length == 0 ? null : Encoding.UTF8.GetString(body.ToArray());
    }

    static async Task<(bool Ok, string Message)> PushOutboxBmsgAsync(ulong btAddr, string recipient, string body, CancellationToken ct)
    {
        try
        {
            using var sock = await ConnectMapAsync(btAddr, ct).ConfigureAwait(false);
            if (sock is null) return (false, "Message permission needed on phone — tap Repair");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var cancelClose = timeout.Token.Register(() => { try { sock.Dispose(); } catch { } });
            using var inStream = sock.InputStream.AsStreamForRead();
            using var outStream = sock.OutputStream.AsStreamForWrite();

            var conn = BuildObexConnect();
            await outStream.WriteAsync(conn, timeout.Token).ConfigureAwait(false);
            await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
            var connResp = await ReadObexPacketAsync(inStream, timeout.Token).ConfigureAwait(false);
            if (connResp is null || connResp[0] != 0xA0) return (false, "Phone declined Bluetooth message connection");
            uint? cid = ExtractConnectionId(connResp);

            if (!await SetPathAsync(outStream, inStream, cid, "telecom", timeout.Token).ConfigureAwait(false) ||
                !await SetPathAsync(outStream, inStream, cid, "msg", timeout.Token).ConfigureAwait(false))
                return (false, "Phone declined Bluetooth message folder access");

            var bmsg = Encoding.UTF8.GetBytes(BuildBmsgPayload(recipient, body));
            var put = BuildObexPutMessage(cid, "outbox", bmsg);
            await outStream.WriteAsync(put, timeout.Token).ConfigureAwait(false);
            await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
            var resp = await ReadObexPacketAsync(inStream, timeout.Token).ConfigureAwait(false);
            if (resp is { Length: > 0 } && resp[0] == 0xA0)
                return (true, $"Sent to {recipient}");
            var code = resp is { Length: > 0 } ? $"0x{resp[0]:X2}" : "no reply";
            return (false, $"Phone blocked send ({code}) — tap Repair or allow Message Access");
        }
        catch (Exception ex)
        {
            return (false, $"Send failed: {ex.Message}");
        }
    }

    static byte[] BuildObexConnect()
    {
        using var ms = new MemoryStream();
        ms.Write([0x80, 0x00, 0x00, 0x10, 0x00, 0x10, 0x00]);
        ms.WriteByte(0x46);
        WriteUInt16BE(ms, (ushort)(3 + MapTargetUuid.Length));
        ms.Write(MapTargetUuid);
        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        return buf;
    }

    static async Task<bool> SetPathAsync(Stream outS, Stream inS, uint? cid, string folder, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        ms.Write([0x85, 0x00, 0x00, 0x02, 0x00]); // SETPATH flags=0x02 (dont create)
        if (cid is uint c)
        {
            ms.WriteByte(0xCB);
            WriteUInt32BE(ms, c);
        }
        var nb = Encoding.BigEndianUnicode.GetBytes($"{folder}\0");
        ms.WriteByte(0x01);
        WriteUInt16BE(ms, (ushort)(3 + nb.Length));
        ms.Write(nb);
        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        await outS.WriteAsync(buf, ct).ConfigureAwait(false);
        await outS.FlushAsync(ct).ConfigureAwait(false);
        var resp = await ReadObexPacketAsync(inS, ct).ConfigureAwait(false);
        return resp is { Length: > 0 } && resp[0] == 0xA0;
    }

    static byte[] BuildObexGetListing(uint? cid, string folder)
    {
        using var ms = new MemoryStream();
        ms.Write([0x83, 0x00, 0x00]);
        if (cid is uint c)
        {
            ms.WriteByte(0xCB);
            WriteUInt32BE(ms, c);
        }
        var nb = Encoding.BigEndianUnicode.GetBytes($"{folder}\0");
        ms.WriteByte(0x01);
        WriteUInt16BE(ms, (ushort)(3 + nb.Length));
        ms.Write(nb);
        var tb = Encoding.ASCII.GetBytes("x-bt/MAP-msg-listing\0");
        ms.WriteByte(0x42);
        WriteUInt16BE(ms, (ushort)(3 + tb.Length));
        ms.Write(tb);
        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        return buf;
    }

    static byte[] BuildObexPutMessage(uint? cid, string folder, byte[] bmsg)
    {
        using var ms = new MemoryStream();
        ms.Write([0x82, 0x00, 0x00]); // PUT Final
        if (cid is uint c)
        {
            ms.WriteByte(0xCB);
            WriteUInt32BE(ms, c);
        }
        var nb = Encoding.BigEndianUnicode.GetBytes($"{folder}\0");
        ms.WriteByte(0x01);
        WriteUInt16BE(ms, (ushort)(3 + nb.Length));
        ms.Write(nb);
        var tb = Encoding.ASCII.GetBytes("x-bt/message\0");
        ms.WriteByte(0x42);
        WriteUInt16BE(ms, (ushort)(3 + tb.Length));
        ms.Write(tb);
        ms.WriteByte(0x49); // End of Body
        WriteUInt16BE(ms, (ushort)(3 + bmsg.Length));
        ms.Write(bmsg);
        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        return buf;
    }

    static byte[] BuildObexContinueGet(uint? cid)
    {
        using var ms = new MemoryStream();
        ms.Write([0x83, 0x00, 0x00]);
        if (cid is uint c)
        {
            ms.WriteByte(0xCB);
            WriteUInt32BE(ms, c);
        }
        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        return buf;
    }

    static async Task<byte[]?> ReadObexPacketAsync(Stream s, CancellationToken ct)
    {
        var hdr = new byte[3];
        if (!await ReadExactAsync(s, hdr, ct).ConfigureAwait(false)) return null;
        int len = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(1, 2));
        if (len < 3) return null;
        var pkt = new byte[len];
        hdr.CopyTo(pkt, 0);
        if (len > 3 && !await ReadExactAsync(s, pkt.AsMemory(3, len - 3), ct).ConfigureAwait(false)) return null;
        return pkt;
    }

    static async Task<bool> ReadExactAsync(Stream s, Memory<byte> dst, CancellationToken ct)
    {
        int read = 0;
        while (read < dst.Length)
        {
            int n = await s.ReadAsync(dst[read..], ct).ConfigureAwait(false);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    static uint? ExtractConnectionId(byte[] resp)
    {
        int i = 7;
        while (i < resp.Length)
        {
            byte id = resp[i];
            int hi = id & 0xC0;
            if (hi == 0xC0)
            {
                if (i + 5 > resp.Length) break;
                if (id == 0xCB) return BinaryPrimitives.ReadUInt32BigEndian(resp.AsSpan(i + 1, 4));
                i += 5;
            }
            else if (hi == 0x80) i += 2;
            else
            {
                if (i + 3 > resp.Length) break;
                int len = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(i + 1, 2));
                if (len < 3) break;
                i += len;
            }
        }
        return null;
    }

    static void AppendObexBody(byte[] resp, MemoryStream dst)
    {
        int i = 3;
        while (i < resp.Length)
        {
            byte id = resp[i];
            int hi = id & 0xC0;
            if (hi == 0xC0) i += 5;
            else if (hi == 0x80) i += 2;
            else
            {
                if (i + 3 > resp.Length) break;
                int len = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(i + 1, 2));
                if (len < 3 || i + len > resp.Length) break;
                if (id is 0x48 or 0x49 && len > 3) dst.Write(resp, i + 3, len - 3);
                i += len;
            }
        }
    }

    static void WriteUInt16BE(Stream s, ushort val)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, val);
        s.Write(b);
    }

    static void WriteUInt32BE(Stream s, uint val)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, val);
        s.Write(b);
    }
}
