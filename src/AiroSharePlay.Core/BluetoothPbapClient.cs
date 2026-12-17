using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;

namespace AiroSharePlay.Core;

public sealed record BluetoothContactItem(string Name, string Phone, string Source);
public sealed record BluetoothRecentCallItem(string Name, string Phone, string CallType, string TimestampText, string RawTimestamp);

/// <summary>
/// Reads phonebook contacts from paired/connected phones over Bluetooth PBAP (0x112F OBEX vCard),
/// Windows Contacts folder, and persisted local Bluetooth quick contacts.
/// </summary>
public sealed class BluetoothContactsStore
{
    static readonly Guid PbapServiceUuid = new("0000112f-0000-1000-8000-00805f9b34fb");
    static readonly byte[] PbapTargetUuid =
    [
        0x79, 0x61, 0x35, 0xF0, 0xF0, 0xC5, 0x11, 0xD8,
        0x09, 0x66, 0x08, 0x00, 0x20, 0x0C, 0x9A, 0x66,
    ];

    readonly object _gate = new();
    readonly SemaphoreSlim _pbapOpLock = new(1, 1);
    readonly List<BluetoothContactItem> _contacts = [];
    readonly List<BluetoothRecentCallItem> _recentCalls = [];
    string _status = "";
    string _recentsStatus = "";
    bool _syncFailed;

    public event Action? Changed;

    public IReadOnlyList<BluetoothContactItem> Contacts
    {
        get { lock (_gate) return _contacts.ToArray(); }
    }

    public IReadOnlyList<BluetoothRecentCallItem> RecentCalls
    {
        get { lock (_gate) return _recentCalls.ToArray(); }
    }

    public string StatusText
    {
        get { lock (_gate) return _status; }
    }

    public string RecentsStatusText
    {
        get { lock (_gate) return _recentsStatus; }
    }

    public bool SyncFailed
    {
        get { lock (_gate) return _syncFailed; }
    }

    static string StorePath => Path.Combine(AppLogger.DataDir, "bt-contacts.json");

    public void LoadLocal()
    {
        var items = new List<BluetoothContactItem>();
        try
        {
            if (File.Exists(StorePath))
            {
                var json = File.ReadAllText(StorePath, Encoding.UTF8);
                var parsed = JsonSerializer.Deserialize<List<BluetoothContactItem>>(json);
                if (parsed is not null)
                    items.AddRange(parsed.Where(c => !string.Equals(c.Source, "Recent Call", StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch { }

        foreach (var win in LoadWindowsContacts())
        {
            if (!items.Any(x => SamePhone(x.Phone, win.Phone)))
                items.Add(win);
        }

        lock (_gate)
        {
            _contacts.Clear();
            _contacts.AddRange(items.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase));
            SaveLocked();
        }
        Changed?.Invoke();
    }

    public void AddOrUpdateContact(string name, string phone, string source = "Saved")
    {
        var cleanPhone = BluetoothCallService.SanitizePhoneNumber(phone);
        var cleanName = string.IsNullOrWhiteSpace(name) ? cleanPhone : name.Trim();
        if (string.IsNullOrEmpty(cleanPhone)) return;

        lock (_gate)
        {
            _contacts.RemoveAll(c => SamePhone(c.Phone, cleanPhone));
            _contacts.Add(new BluetoothContactItem(cleanName, cleanPhone, source));
            _contacts.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            SaveLocked();
        }
        Changed?.Invoke();
    }

    public void RecordCaller(string? callerName)
    {
        if (string.IsNullOrWhiteSpace(callerName)) return;
        var trimmed = callerName.Trim();
        var digits = BluetoothCallService.SanitizePhoneNumber(trimmed);
        if (digits.Length < 3) return;
        // Recent/unsaved callers belong in Recents, never in saved Contacts.
        RecordCallEntry(digits, trimmed, "Incoming");
    }

    public void RecordCallEntry(string? rawNumber, string? name, string callType)
    {
        var strippedNumber = StripDirectionalControls(rawNumber);
        var strippedName = StripDirectionalControls(name);
        if (IsGenericCallPlaceholder(strippedName))
            strippedName = "";

        var cleanPhone = BluetoothCallService.SanitizePhoneNumber(strippedNumber);
        if (cleanPhone.Length < 3 && !string.IsNullOrWhiteSpace(strippedName))
            cleanPhone = BluetoothCallService.SanitizePhoneNumber(strippedName);
        if (string.IsNullOrEmpty(cleanPhone) && string.IsNullOrWhiteSpace(strippedName))
            return;

        var now = DateTime.Now;
        var rawTs = now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        var tsText = FormatRecentTimestamp(now);
        string resolvedName;
        lock (_gate)
        {
            resolvedName = ResolveContactNameLocked(strippedName, cleanPhone);
            if (string.IsNullOrWhiteSpace(resolvedName) && string.IsNullOrWhiteSpace(cleanPhone))
                return;
            if (string.IsNullOrWhiteSpace(resolvedName))
                resolvedName = cleanPhone;
            _recentCalls.Insert(0, new BluetoothRecentCallItem(resolvedName, cleanPhone, NormalizeCallType(callType), tsText, rawTs));
            if (_recentCalls.Count > 120)
                _recentCalls.RemoveRange(120, _recentCalls.Count - 120);
            _recentsStatus = $"Loaded {_recentCalls.Count} recent call{(_recentCalls.Count == 1 ? "" : "s")}";
        }
        Changed?.Invoke();
    }

    internal static string StripDirectionalControls(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            if (ch is '\u200E' or '\u200F' or '\uFEFF' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069'))
                continue;
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    static bool IsGenericCallPlaceholder(string text) =>
        string.Equals(text, "Phone", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(text, "Missed Call", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(text, "Incoming Call", StringComparison.OrdinalIgnoreCase);

    public void ClearRecentCalls()
    {
        lock (_gate)
        {
            _recentCalls.Clear();
            _recentsStatus = "";
        }
        Changed?.Invoke();
    }

    public BluetoothContactItem? FindContact(string? nameOrPhone)
    {
        var clean = StripDirectionalControls(nameOrPhone);
        if (string.IsNullOrWhiteSpace(clean)) return null;
        lock (_gate)
        {
            return _contacts.FirstOrDefault(c =>
                string.Equals(c.Name.Trim(), clean, StringComparison.OrdinalIgnoreCase) ||
                SamePhoneOrSuffix(c.Phone, clean));
        }
    }

    public string ResolveContactName(string? nameOrPhone)
    {
        lock (_gate) return ResolveContactName(_contacts, nameOrPhone);
    }

    public static string ResolveContactName(IReadOnlyList<BluetoothContactItem>? contacts, string? nameOrPhone)
    {
        var clean = StripDirectionalControls(nameOrPhone);
        if (clean.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
            clean = clean[4..].Trim();
        if (string.IsNullOrWhiteSpace(clean)) return "";
        if (contacts is null || contacts.Count == 0 || !LooksLikePhoneAddressing(clean))
            return clean;

        var match = contacts.FirstOrDefault(c => SamePhoneOrSuffix(c.Phone, clean) && !string.IsNullOrWhiteSpace(c.Name));
        return match is not null ? match.Name.Trim() : clean;
    }

    public static bool PhonesMatch(string? a, string? b)
        => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && SamePhoneOrSuffix(a, b);

    static bool LooksLikePhoneAddressing(string value)
    {
        var sanitized = BluetoothCallService.SanitizePhoneNumber(value);
        if (sanitized.Length < 3 || !sanitized.Any(char.IsDigit))
            return false;
        foreach (char ch in value.Trim())
        {
            if (char.IsLetter(ch))
                return false;
        }
        return true;
    }

    string ResolveContactNameLocked(string? candidateName, string cleanPhone)
    {
        if (!string.IsNullOrWhiteSpace(candidateName) &&
            !SamePhone(candidateName, cleanPhone) &&
            !string.Equals(candidateName.Trim(), cleanPhone, StringComparison.OrdinalIgnoreCase))
            return candidateName.Trim();

        var match = _contacts.FirstOrDefault(c => SamePhoneOrSuffix(c.Phone, cleanPhone));
        return match is not null && !string.IsNullOrWhiteSpace(match.Name) ? match.Name : cleanPhone;
    }

    public async Task SyncContactsAndRecentsAsync(IEnumerable<ulong> candidateAddresses, CancellationToken ct = default)
    {
        await _pbapOpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (pbVcf, recVcf) = await SyncSinglePbapAddressAsync(candidateAddresses, pullContacts: true, pullRecents: true, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(pbVcf))
                ApplyParsedContacts(ParseVcfContacts(pbVcf));
            else
                FinalizeContactsStatus(tried: candidateAddresses.Any(a => a != 0) ? 1 : 0, totalPulled: 0);

            var parsedRecents = new List<BluetoothRecentCallItem>();
            if (!string.IsNullOrWhiteSpace(recVcf))
            {
                IReadOnlyList<BluetoothContactItem> known;
                lock (_gate) known = _contacts.ToArray();
                parsedRecents.AddRange(ParseVcfRecentCalls(recVcf, known, "Incoming"));
                AppLogger.Write("pbap", $"PBAP cch.vcf parsed {parsedRecents.Count} recent call(s) from {recVcf.Length} chars");
            }

            if (parsedRecents.Count > 0)
                ApplyParsedRecents(parsedRecents, tried: 1);
            else
                await SyncRecentCallsUnlockedAsync(candidateAddresses, ct).ConfigureAwait(false);
        }
        finally
        {
            _pbapOpLock.Release();
        }
    }

    public Task<(bool Ok, string Message)> SyncFromBluetoothDevicesAsync(IEnumerable<ulong> candidateAddresses, CancellationToken ct = default)
        => SyncContactsOnlyAsync(candidateAddresses, ct);

    async Task<(bool Ok, string Message)> SyncContactsOnlyAsync(IEnumerable<ulong> candidateAddresses, CancellationToken ct)
    {
        await _pbapOpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int totalPulled = 0;
            int tried = 0;
            foreach (var addr in candidateAddresses.Distinct())
            {
                if (addr == 0) continue;
                tried++;
                try
                {
                    var vcf = await FetchPbapVcardAsync(addr, ["telecom/pb.vcf"], filterProps: true, ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(vcf)) continue;
                    var parsed = ParseVcfContacts(vcf);
                    if (parsed.Count == 0) continue;
                    totalPulled += MergeContacts(parsed);
                    break;
                }
                catch (Exception ex)
                {
                    AppLogger.Write("pbap", $"PBAP sync attempt {addr:X12} failed: {ex.Message}");
                }
            }
            var msg = FinalizeContactsStatus(tried, totalPulled);
            return (totalPulled > 0, msg);
        }
        finally
        {
            _pbapOpLock.Release();
        }
    }

    public async Task<(bool Ok, string Message)> SyncRecentCallsAsync(IEnumerable<ulong> candidateAddresses, CancellationToken ct = default)
    {
        await _pbapOpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SyncRecentCallsUnlockedAsync(candidateAddresses, ct).ConfigureAwait(false);
        }
        finally
        {
            _pbapOpLock.Release();
        }
    }

    async Task<(bool Ok, string Message)> SyncRecentCallsUnlockedAsync(IEnumerable<ulong> candidateAddresses, CancellationToken ct)
    {
        var collected = new List<BluetoothRecentCallItem>();
        int tried = 0;
        IReadOnlyList<BluetoothContactItem> known;
        lock (_gate) known = _contacts.ToArray();

        foreach (var addr in candidateAddresses.Distinct())
        {
            if (addr == 0) continue;
            tried++;
            try
            {
                var fetched = await FetchPbapRecentsSessionAsync(addr, ct).ConfigureAwait(false);
                foreach (var (path, fallbackType, vcf) in fetched)
                {
                    if (string.IsNullOrWhiteSpace(vcf)) continue;
                    var parsed = ParseVcfRecentCalls(vcf, known, fallbackType);
                    AppLogger.Write("pbap", $"PBAP {path} parsed {parsed.Count} call(s) from {vcf.Length} chars");
                    collected.AddRange(parsed);
                }
                if (collected.Count > 0) break;
            }
            catch (Exception ex)
            {
                AppLogger.Write("pbap", $"PBAP recents attempt {addr:X12} failed: {ex.Message}");
            }
        }

        return ApplyParsedRecents(collected, tried);
    }

    int MergeContacts(List<BluetoothContactItem> parsed)
    {
        lock (_gate)
        {
            _contacts.RemoveAll(c =>
                string.Equals(c.Source, "Phone", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Source, "Recent Call", StringComparison.OrdinalIgnoreCase));
            foreach (var c in parsed)
            {
                if (!_contacts.Any(existing => SamePhone(existing.Phone, c.Phone)))
                    _contacts.Add(c);
            }
            _contacts.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            SaveLocked();
        }
        return parsed.Count;
    }

    void ApplyParsedContacts(List<BluetoothContactItem> parsed)
    {
        int pulled = parsed.Count > 0 ? MergeContacts(parsed) : 0;
        FinalizeContactsStatus(tried: 1, pulled);
    }

    string FinalizeContactsStatus(int tried, int totalPulled)
    {
        bool hadContacts;
        lock (_gate) hadContacts = _contacts.Count > 0;
        var msg = totalPulled > 0
            ? $"Synced {totalPulled} contact{(totalPulled == 1 ? "" : "s")} from phone"
            : (tried == 0
                ? "Connect a phone over Bluetooth to load contacts"
                : "Contacts permission needed on phone — tap Repair");
        lock (_gate)
        {
            _status = msg;
            _syncFailed = totalPulled == 0 && !hadContacts;
        }
        Changed?.Invoke();
        return msg;
    }

    (bool Ok, string Message) ApplyParsedRecents(List<BluetoothRecentCallItem> collected, int tried)
    {
        if (collected.Count > 0)
        {
            var ordered = collected
                .OrderByDescending(r => r.RawTimestamp, StringComparer.Ordinal)
                .Take(100)
                .ToList();
            lock (_gate)
            {
                _recentCalls.Clear();
                _recentCalls.AddRange(ordered);
                _recentsStatus = $"Synced {ordered.Count} recent call{(ordered.Count == 1 ? "" : "s")} from phone";
            }
        }
        else
        {
            lock (_gate)
            {
                _recentsStatus = tried == 0
                    ? "Connect a phone over Bluetooth to load recent calls"
                    : (_recentCalls.Count > 0
                        ? $"Showing {_recentCalls.Count} local call{(_recentCalls.Count == 1 ? "" : "s")}"
                        : "No recent calls permission or history — tap Repair");
            }
        }

        Changed?.Invoke();
        return (collected.Count > 0, RecentsStatusText);
    }

    async Task<(string? ContactsVcf, string? RecentsVcf)> SyncSinglePbapAddressAsync(
        IEnumerable<ulong> candidateAddresses, bool pullContacts, bool pullRecents, CancellationToken ct)
    {
        foreach (var addr in candidateAddresses.Distinct())
        {
            if (addr == 0) continue;
            try
            {
                var (c, r) = await FetchPbapContactsAndRecentsSessionAsync(addr, pullContacts, pullRecents, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(c) || !string.IsNullOrWhiteSpace(r))
                    return (c, r);
            }
            catch (Exception ex)
            {
                AppLogger.Write("pbap", $"PBAP combined sync {addr:X12} failed: {ex.Message}");
            }
        }
        return (null, null);
    }

    public Task<(string? ContactsVcf, string? RecentsVcf)> FetchContactsAndRecentsForSessionAsync(
        ulong btAddr, CancellationToken ct = default)
        => FetchPbapContactsAndRecentsSessionAsync(btAddr, pullContacts: true, pullRecents: true, ct);

    static async Task<string?> FetchPbapVcardAsync(ulong btAddr, string[] paths, bool filterProps, CancellationToken ct)
    {
        using var dev = await BluetoothDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
        if (dev is null) return null;

        var res = await dev.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(PbapServiceUuid), BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        var svc = res.Services.FirstOrDefault();
        if (svc is null) return null;

        try { await svc.RequestAccessAsync().AsTask(ct).ConfigureAwait(false); } catch { }

        StreamSocket? sock = null;
        foreach (var level in new[]
        {
            svc.ProtectionLevel,
            SocketProtectionLevel.BluetoothEncryptionWithAuthentication,
            SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication,
        }.Distinct())
        {
            var candidate = new StreamSocket();
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(TimeSpan.FromSeconds(6));
                await candidate.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName, level).AsTask(t.Token).ConfigureAwait(false);
                sock = candidate;
                break;
            }
            catch
            {
                candidate.Dispose();
            }
        }
        if (sock is null) return null;
        using var ownedSock = sock;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        using var cancelClose = timeout.Token.Register(() => { try { ownedSock.Dispose(); } catch { } });

        using var inStream = sock.InputStream.AsStreamForRead();
        using var outStream = sock.OutputStream.AsStreamForWrite();

        // 1. OBEX CONNECT (0x80) with PBAP Target header (0x46)
        var connectReq = BuildObexConnectPacket();
        await outStream.WriteAsync(connectReq, timeout.Token).ConfigureAwait(false);
        await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
        var connectResp = await ReadObexPacketAsync(inStream, timeout.Token).ConfigureAwait(false);
        if (connectResp is null || connectResp[0] != 0xA0)
        {
            AppLogger.Write("pbap", $"PBAP OBEX CONNECT rejected: 0x{(connectResp is { Length: > 0 } ? connectResp[0].ToString("X2") : "none")}");
            return null;
        }

        uint? connId = ExtractConnectionId(connectResp);
        string? resultVcf = null;

        foreach (var pbPath in paths)
        {
            resultVcf = await FetchSingleObexObjectAsync(inStream, outStream, connId, pbPath, filterProps, timeout.Token, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(resultVcf))
                break;
        }

        try
        {
            var disc = BuildObexDisconnect(connId);
            await outStream.WriteAsync(disc, timeout.Token).ConfigureAwait(false);
            await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch { }

        try { await Task.Delay(250, ct).ConfigureAwait(false); } catch { }
        return resultVcf;
    }

    static async Task<(string? ContactsVcf, string? RecentsVcf)> FetchPbapContactsAndRecentsSessionAsync(
        ulong btAddr, bool pullContacts, bool pullRecents, CancellationToken ct)
    {
        using var dev = await BluetoothDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
        if (dev is null) return (null, null);

        var res = await dev.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(PbapServiceUuid), BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        var svc = res.Services.FirstOrDefault();
        if (svc is null) return (null, null);

        try { await svc.RequestAccessAsync().AsTask(ct).ConfigureAwait(false); } catch { }

        StreamSocket? sock = null;
        foreach (var level in new[]
        {
            svc.ProtectionLevel,
            SocketProtectionLevel.BluetoothEncryptionWithAuthentication,
            SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication,
        }.Distinct())
        {
            var candidate = new StreamSocket();
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(TimeSpan.FromSeconds(6));
                await candidate.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName, level).AsTask(t.Token).ConfigureAwait(false);
                sock = candidate;
                break;
            }
            catch
            {
                candidate.Dispose();
            }
        }
        if (sock is null) return (null, null);
        using var ownedSock = sock;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(24));
        using var cancelClose = timeout.Token.Register(() => { try { ownedSock.Dispose(); } catch { } });

        using var inStream = sock.InputStream.AsStreamForRead();
        using var outStream = sock.OutputStream.AsStreamForWrite();

        var connectReq = BuildObexConnectPacket();
        await outStream.WriteAsync(connectReq, timeout.Token).ConfigureAwait(false);
        await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
        var connectResp = await ReadObexPacketAsync(inStream, timeout.Token).ConfigureAwait(false);
        if (connectResp is null || connectResp[0] != 0xA0)
            return (null, null);

        uint? connId = ExtractConnectionId(connectResp);
        // Pull compact recent calls (cch.vcf) first so call history never stalls behind large contact books,
        // and preserve recents even if contacts pull subsequently times out.
        string? recentsVcf = null;
        if (pullRecents)
        {
            try { recentsVcf = await FetchSingleObexObjectAsync(inStream, outStream, connId, "telecom/cch.vcf", filterProps: false, timeout.Token, ct).ConfigureAwait(false); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { AppLogger.Write("pbap", $"PBAP cch.vcf note: {ex.Message}"); }
        }
        string? contactsVcf = null;
        if (pullContacts && !timeout.IsCancellationRequested)
        {
            try { contactsVcf = await FetchSingleObexObjectAsync(inStream, outStream, connId, "telecom/pb.vcf", filterProps: true, timeout.Token, ct).ConfigureAwait(false); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { AppLogger.Write("pbap", $"PBAP pb.vcf note: {ex.Message}"); }
        }

        try
        {
            var disc = BuildObexDisconnect(connId);
            await outStream.WriteAsync(disc, timeout.Token).ConfigureAwait(false);
            await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch { }

        try { await Task.Delay(250, ct).ConfigureAwait(false); } catch { }
        return (contactsVcf, recentsVcf);
    }

    static async Task<List<(string Path, string FallbackType, string? Vcf)>> FetchPbapRecentsSessionAsync(
        ulong btAddr, CancellationToken ct)
    {
        var results = new List<(string Path, string FallbackType, string? Vcf)>();
        using var dev = await BluetoothDevice.FromBluetoothAddressAsync(btAddr).AsTask(ct).ConfigureAwait(false);
        if (dev is null) return results;

        var res = await dev.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(PbapServiceUuid), BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        var svc = res.Services.FirstOrDefault();
        if (svc is null) return results;

        try { await svc.RequestAccessAsync().AsTask(ct).ConfigureAwait(false); } catch { }

        StreamSocket? sock = null;
        foreach (var level in new[]
        {
            svc.ProtectionLevel,
            SocketProtectionLevel.BluetoothEncryptionWithAuthentication,
            SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication,
        }.Distinct())
        {
            var candidate = new StreamSocket();
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(TimeSpan.FromSeconds(5));
                await candidate.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName, level).AsTask(t.Token).ConfigureAwait(false);
                sock = candidate;
                break;
            }
            catch
            {
                candidate.Dispose();
            }
        }
        if (sock is null) return results;
        using var ownedSock = sock;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var cancelClose = timeout.Token.Register(() => { try { ownedSock.Dispose(); } catch { } });

        using var inStream = sock.InputStream.AsStreamForRead();
        using var outStream = sock.OutputStream.AsStreamForWrite();

        var connectReq = BuildObexConnectPacket();
        await outStream.WriteAsync(connectReq, timeout.Token).ConfigureAwait(false);
        await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
        var connectResp = await ReadObexPacketAsync(inStream, timeout.Token).ConfigureAwait(false);
        if (connectResp is null || connectResp[0] != 0xA0)
        {
            AppLogger.Write("pbap", $"PBAP recents OBEX CONNECT rejected: 0x{(connectResp is { Length: > 0 } ? connectResp[0].ToString("X2") : "none")}");
            return results;
        }

        uint? connId = ExtractConnectionId(connectResp);
        var cch = await FetchSingleObexObjectAsync(inStream, outStream, connId, "telecom/cch.vcf", filterProps: false, timeout.Token, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(cch))
        {
            results.Add(("telecom/cch.vcf", "Incoming", cch));
        }
        else
        {
            foreach (var (path, fallbackType) in new[]
            {
                ("telecom/ich.vcf", "Incoming"),
                ("telecom/och.vcf", "Outgoing"),
                ("telecom/mch.vcf", "Missed"),
            })
            {
                if (timeout.IsCancellationRequested) break;
                var part = await FetchSingleObexObjectAsync(inStream, outStream, connId, path, filterProps: false, timeout.Token, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(part))
                    results.Add((path, fallbackType, part));
            }
        }

        try
        {
            var disc = BuildObexDisconnect(connId);
            await outStream.WriteAsync(disc, timeout.Token).ConfigureAwait(false);
            await outStream.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch { }

        try { await Task.Delay(200, ct).ConfigureAwait(false); } catch { }
        return results;
    }

    static async Task<string?> FetchSingleObexObjectAsync(
        Stream inStream, Stream outStream, uint? connId, string pbPath, bool filterProps, CancellationToken timeoutToken, CancellationToken callerCt)
    {
        var allBytes = new MemoryStream();
        var getReq = BuildObexGetPhonebookPacket(connId, pbPath, includeAppParams: true, filterProps: filterProps);
        await outStream.WriteAsync(getReq, timeoutToken).ConfigureAwait(false);
        await outStream.FlushAsync(timeoutToken).ConfigureAwait(false);

        byte finalCode = 0;
        try
        {
            while (!timeoutToken.IsCancellationRequested)
            {
                var resp = await ReadObexPacketAsync(inStream, timeoutToken).ConfigureAwait(false);
                if (resp is null || resp.Length < 3) break;
                finalCode = resp[0];
                AppendObexBody(resp, allBytes);
                if (finalCode == 0x90)
                {
                    var next = BuildObexContinueGet(connId);
                    await outStream.WriteAsync(next, timeoutToken).ConfigureAwait(false);
                    await outStream.FlushAsync(timeoutToken).ConfigureAwait(false);
                }
                else break;
            }
        }
        catch (OperationCanceledException) when (allBytes.Length > 0 && !callerCt.IsCancellationRequested)
        {
            AppLogger.Write("pbap", $"PBAP partial read preserved ({allBytes.Length} bytes) for {pbPath}");
        }

        if (allBytes.Length > 0)
        {
            AppLogger.Write("pbap", $"PBAP fetched {allBytes.Length} bytes from {pbPath} (code=0x{finalCode:X2})");
            return Encoding.UTF8.GetString(allBytes.ToArray());
        }

        if (finalCode != 0 && finalCode != 0xA0)
        {
            var all2 = new MemoryStream();
            var req2 = BuildObexGetPhonebookPacket(connId, pbPath, includeAppParams: false, filterProps: false);
            await outStream.WriteAsync(req2, timeoutToken).ConfigureAwait(false);
            await outStream.FlushAsync(timeoutToken).ConfigureAwait(false);
            while (!timeoutToken.IsCancellationRequested)
            {
                var resp = await ReadObexPacketAsync(inStream, timeoutToken).ConfigureAwait(false);
                if (resp is null || resp.Length < 3) break;
                byte c = resp[0];
                AppendObexBody(resp, all2);
                if (c == 0x90)
                {
                    var next = BuildObexContinueGet(connId);
                    await outStream.WriteAsync(next, timeoutToken).ConfigureAwait(false);
                    await outStream.FlushAsync(timeoutToken).ConfigureAwait(false);
                }
                else break;
            }
            if (all2.Length > 0)
            {
                AppLogger.Write("pbap", $"PBAP fetched {all2.Length} bytes (no-appparams) from {pbPath}");
                return Encoding.UTF8.GetString(all2.ToArray());
            }
        }

        return null;
    }

    static byte[] BuildObexConnectPacket()
    {
        using var ms = new MemoryStream();
        ms.Write([0x80, 0x00, 0x00, 0x10, 0x00, 0x10, 0x00]); // CONNECT, ver 1.0, flags 0, max 4096
        ms.WriteByte(0x46); // Target
        WriteUInt16BE(ms, (ushort)(3 + PbapTargetUuid.Length));
        ms.Write(PbapTargetUuid);
        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        return buf;
    }

    static byte[] BuildObexGetPhonebookPacket(uint? connId, string objectName, bool includeAppParams, bool filterProps)
    {
        using var ms = new MemoryStream();
        ms.Write([0x83, 0x00, 0x00]); // GET Final
        if (connId is uint cid)
        {
            ms.WriteByte(0xCB);
            Span<byte> c4 = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(c4, cid);
            ms.Write(c4);
        }
        var nameBytes = Encoding.BigEndianUnicode.GetBytes($"{objectName}\0");
        ms.WriteByte(0x01); // Name (UTF-16BE + null)
        WriteUInt16BE(ms, (ushort)(3 + nameBytes.Length));
        ms.Write(nameBytes);

        var typeBytes = Encoding.ASCII.GetBytes("x-bt/phonebook\0");
        ms.WriteByte(0x42); // Type
        WriteUInt16BE(ms, (ushort)(3 + typeBytes.Length));
        ms.Write(typeBytes);

        if (includeAppParams)
        {
            // Contacts filter PropertySelector=0x87 (VERSION|FN|N|TEL, omits PHOTO).
            // Call history sets filterProps=false so X-IRMC-CALL-DATETIME is preserved.
            byte[] appParams = filterProps
                ? [0x06, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x87, 0x07, 0x01, 0x01, 0x04, 0x02, 0xFF, 0xFF]
                : [0x07, 0x01, 0x01, 0x04, 0x02, 0xFF, 0xFF];
            ms.WriteByte(0x4C);
            WriteUInt16BE(ms, (ushort)(3 + appParams.Length));
            ms.Write(appParams);
        }

        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        return buf;
    }

    static byte[] BuildObexContinueGet(uint? connId)
    {
        using var ms = new MemoryStream();
        ms.Write([0x83, 0x00, 0x00]);
        if (connId is uint cid)
        {
            ms.WriteByte(0xCB);
            Span<byte> c4 = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(c4, cid);
            ms.Write(c4);
        }
        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        return buf;
    }

    static byte[] BuildObexDisconnect(uint? connId)
    {
        using var ms = new MemoryStream();
        ms.Write([0x81, 0x00, 0x00]);
        if (connId is uint cid)
        {
            ms.WriteByte(0xCB);
            Span<byte> c4 = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(c4, cid);
            ms.Write(c4);
        }
        var buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1, 2), (ushort)buf.Length);
        return buf;
    }

    static async Task<byte[]?> ReadObexPacketAsync(Stream s, CancellationToken ct)
    {
        var hdr = new byte[3];
        if (!await ReadExactAsync(s, hdr, ct).ConfigureAwait(false)) return null;
        int totalLen = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(1, 2));
        if (totalLen < 3) return null;
        var pkt = new byte[totalLen];
        hdr.CopyTo(pkt, 0);
        if (totalLen > 3 && !await ReadExactAsync(s, pkt.AsMemory(3, totalLen - 3), ct).ConfigureAwait(false))
            return null;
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
        int i = 7; // after CONNECT 7-byte header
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
                if (id is 0x48 or 0x49 && len > 3)
                    dst.Write(resp, i + 3, len - 3);
                i += len;
            }
        }
    }

    public static List<BluetoothContactItem> ParseVcfContacts(string vcf)
    {
        var list = new List<BluetoothContactItem>();
        if (string.IsNullOrWhiteSpace(vcf)) return list;

        // Unfold RFC 2425 / vCard 2.1 QUOTED-PRINTABLE soft line wraps and decode UTF-8
        var normalized = UnfoldVcardLines(vcf);
        string? curName = null;
        var curPhones = new List<string>();
        foreach (var rawLine in normalized.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var line = rawLine.Trim();
            if (line.Equals("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                curName = null;
                curPhones.Clear();
            }
            else if (line.Equals("END:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var p in curPhones)
                {
                    var clean = BluetoothCallService.SanitizePhoneNumber(p);
                    if (!string.IsNullOrEmpty(clean))
                        list.Add(new BluetoothContactItem(string.IsNullOrWhiteSpace(curName) ? clean : curName!, clean, "Phone"));
                }
            }
            else if (line.StartsWith("FN:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("FN;", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0) curName = DecodeVcardValue(line[..colon], line[(colon + 1)..]);
            }
            else if (string.IsNullOrWhiteSpace(curName) && (line.StartsWith("N:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("N;", StringComparison.OrdinalIgnoreCase)))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0)
                {
                    var decoded = DecodeVcardValue(line[..colon], line[(colon + 1)..]);
                    var parts = decoded.Split(';').Select(p => p.Trim()).Where(p => p.Length > 0);
                    curName = string.Join(" ", parts.Reverse());
                }
            }
            else if (line.StartsWith("TEL", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0) curPhones.Add(line[(colon + 1)..].Trim());
            }
        }
        return list;
    }

    public static List<BluetoothRecentCallItem> ParseVcfRecentCalls(
        string vcf,
        IReadOnlyList<BluetoothContactItem>? knownContacts = null,
        string defaultCallType = "Incoming")
    {
        var list = new List<BluetoothRecentCallItem>();
        if (string.IsNullOrWhiteSpace(vcf)) return list;

        var normalized = UnfoldVcardLines(vcf.TrimStart('\uFEFF'));
        string? curName = null;
        string? curPhone = null;
        string curType = NormalizeCallType(defaultCallType);
        string curRawTs = "";
        string curTsText = "";

        foreach (var rawLine in normalized.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var line = StripVcardGroup(rawLine.Trim());
            if (line.Length == 0) continue;
            if (line.Equals("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                curName = null;
                curPhone = null;
                curType = NormalizeCallType(defaultCallType);
                curRawTs = "";
                curTsText = "";
            }
            else if (line.Equals("END:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                var cleanPhone = BluetoothCallService.SanitizePhoneNumber(curPhone);
                if (string.IsNullOrEmpty(cleanPhone) && string.IsNullOrWhiteSpace(curName))
                    continue;

                var resolvedName = !string.IsNullOrWhiteSpace(curName) && !SamePhone(curName, cleanPhone)
                    ? curName!.Trim()
                    : (knownContacts?.FirstOrDefault(c => SamePhoneOrSuffix(c.Phone, cleanPhone))?.Name
                        ?? (string.IsNullOrEmpty(cleanPhone) ? "Unknown Caller" : cleanPhone));

                list.Add(new BluetoothRecentCallItem(
                    resolvedName,
                    cleanPhone,
                    curType,
                    string.IsNullOrWhiteSpace(curTsText) ? curType : curTsText,
                    curRawTs));
            }
            else if (line.StartsWith("FN:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("FN;", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0) curName = DecodeVcardValue(line[..colon], line[(colon + 1)..]);
            }
            else if (string.IsNullOrWhiteSpace(curName) && (line.StartsWith("N:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("N;", StringComparison.OrdinalIgnoreCase)))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0)
                {
                    var decoded = DecodeVcardValue(line[..colon], line[(colon + 1)..]);
                    var parts = decoded.Split(';').Select(p => p.Trim()).Where(p => p.Length > 0);
                    curName = string.Join(" ", parts.Reverse());
                }
            }
            else if (line.StartsWith("TEL", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0 && string.IsNullOrEmpty(curPhone))
                    curPhone = line[(colon + 1)..].Trim();
            }
            else if (line.StartsWith("X-IRMC-CALL-DATETIME", StringComparison.OrdinalIgnoreCase) ||
                     line.StartsWith("CALL-DATETIME", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon >= 0)
                {
                    var hdr = line[..colon].ToUpperInvariant();
                    if (hdr.Contains("DIALED") || hdr.Contains("OUTGOING")) curType = "Outgoing";
                    else if (hdr.Contains("MISSED")) curType = "Missed";
                    else if (hdr.Contains("RECEIVED") || hdr.Contains("INCOMING")) curType = "Incoming";

                    var val = line[(colon + 1)..].Trim();
                    (curRawTs, curTsText) = ParseIrmcTimestamp(val);
                }
            }
        }

        return list.OrderByDescending(r => r.RawTimestamp, StringComparer.Ordinal).ToList();
    }

    static string StripVcardGroup(string line)
    {
        int dot = line.IndexOf('.');
        int colon = line.IndexOf(':');
        int semi = line.IndexOf(';');
        int delim = (colon >= 0 && semi >= 0) ? Math.Min(colon, semi) : Math.Max(colon, semi);
        if (dot > 0 && (delim < 0 || dot < delim))
            return line[(dot + 1)..];
        return line;
    }

    static string NormalizeCallType(string? callType)
    {
        if (string.IsNullOrWhiteSpace(callType)) return "Incoming";
        if (callType.Contains("Out", StringComparison.OrdinalIgnoreCase) || callType.Contains("Dial", StringComparison.OrdinalIgnoreCase))
            return "Outgoing";
        if (callType.Contains("Miss", StringComparison.OrdinalIgnoreCase))
            return "Missed";
        return "Incoming";
    }

    static (string SortKey, string Display) ParseIrmcTimestamp(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ("", "");
        var t = raw.Trim();
        if (t.EndsWith('Z') && DateTime.TryParseExact(t, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utcDt))
        {
            var local = utcDt.ToLocalTime();
            return (local.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture), FormatRecentTimestamp(local));
        }
        if (DateTime.TryParseExact(t, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var localDt))
            return (localDt.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture), FormatRecentTimestamp(localDt));
        if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
        {
            var local = dto.LocalDateTime;
            return (local.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture), FormatRecentTimestamp(local));
        }
        return (t, t);
    }

    static string FormatRecentTimestamp(DateTime local)
    {
        var today = DateTime.Today;
        var timePart = local.ToString("h:mm tt", CultureInfo.InvariantCulture);
        if (local.Date == today) return $"Today · {timePart}";
        if (local.Date == today.AddDays(-1)) return $"Yesterday · {timePart}";
        return $"{local.ToString("d MMM", CultureInfo.InvariantCulture)} · {timePart}";
    }

    static bool SamePhoneOrSuffix(string a, string b)
    {
        var sa = BluetoothCallService.SanitizePhoneNumber(a);
        var sb = BluetoothCallService.SanitizePhoneNumber(b);
        if (string.IsNullOrEmpty(sa) || string.IsNullOrEmpty(sb)) return false;
        if (string.Equals(sa, sb, StringComparison.Ordinal)) return true;
        return sa.Length >= 10 && sb.Length >= 10 &&
               string.Equals(sa[^10..], sb[^10..], StringComparison.Ordinal);
    }

    internal static string UnfoldVcardLines(string vcf) => vcf
        .Replace("=\r\n", "")
        .Replace("=\n", "")
        .Replace("\r\n ", "")
        .Replace("\r\n\t", "")
        .Replace("\n ", "")
        .Replace("\n\t", "");

    static string DecodeVcardValue(string header, string value)
    {
        var v = value.Trim();
        if (!header.Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase))
            return v;
        var bytes = new List<byte>(v.Length);
        for (int i = 0; i < v.Length; i++)
        {
            if (v[i] == '=' && i + 2 < v.Length &&
                byte.TryParse(v.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
            {
                bytes.Add(b);
                i += 2;
            }
            else if (v[i] != '=')
            {
                bytes.Add((byte)v[i]);
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray()).Trim();
    }

    static List<BluetoothContactItem> LoadWindowsContacts()
    {
        var result = new List<BluetoothContactItem>();
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Contacts");
            if (!Directory.Exists(dir)) return result;
            foreach (var file in Directory.EnumerateFiles(dir, "*.contact"))
            {
                try
                {
                    var doc = XDocument.Load(file);
                    var name = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "FormattedName")?.Value
                               ?? Path.GetFileNameWithoutExtension(file);
                    foreach (var numEl in doc.Descendants().Where(e => e.Name.LocalName == "Number"))
                    {
                        var clean = BluetoothCallService.SanitizePhoneNumber(numEl.Value);
                        if (!string.IsNullOrEmpty(clean))
                            result.Add(new BluetoothContactItem(name.Trim(), clean, "Windows"));
                    }
                }
                catch { }
            }
        }
        catch { }
        return result;
    }

    void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(_contacts), Encoding.UTF8);
        }
        catch { }
    }

    static bool SamePhone(string a, string b) =>
        string.Equals(BluetoothCallService.SanitizePhoneNumber(a), BluetoothCallService.SanitizePhoneNumber(b), StringComparison.Ordinal);

    static void WriteUInt16BE(Stream s, ushort val)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, val);
        s.Write(b);
    }
}
