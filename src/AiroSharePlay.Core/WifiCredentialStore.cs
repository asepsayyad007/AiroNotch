using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AiroSharePlay.Core;

public sealed record SavedWifiCredential(
    string Ssid,
    string? Passphrase,
    bool Open,
    bool AutoConnect,
    bool Hidden,
    DateTime UpdatedUtc);

/// <summary>
/// DPAPI-encrypted per-user Wi-Fi credential vault in %LOCALAPPDATA%\AiroSharePlay\wifi-vault.dat
/// so Wi-Fi credentials entered or imported from Windows persist seamlessly across Windows Wi-Fi
/// and AiroSharePlayService Concurrent Wi-Fi without re-prompting.
/// </summary>
public sealed class WifiCredentialStore
{
    readonly object _gate = new();
    readonly string _filePath;
    readonly List<SavedWifiCredential> _entries = [];

    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    public WifiCredentialStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AiroSharePlay", "wifi-vault.dat")
            : filePath;
        Load();
    }

    public SavedWifiCredential? Get(string ssid)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return null;
        lock (_gate)
            return _entries.FirstOrDefault(e => string.Equals(e.Ssid, ssid, StringComparison.Ordinal));
    }

    public bool Contains(string ssid) => Get(ssid) is not null;

    public IReadOnlyList<SavedWifiCredential> Snapshot()
    {
        lock (_gate) return [.. _entries];
    }

    public void Save(string ssid, string? passphrase, bool open, bool autoConnect = true, bool hidden = false)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return;
        lock (_gate)
        {
            var existing = _entries.FirstOrDefault(e => string.Equals(e.Ssid, ssid, StringComparison.Ordinal));
            var resolvedPass = !string.IsNullOrEmpty(passphrase)
                ? passphrase
                : (open ? null : existing?.Passphrase);
            var resolvedOpen = open || (existing?.Open == true && string.IsNullOrEmpty(resolvedPass));
            if (!resolvedOpen && string.IsNullOrEmpty(resolvedPass))
                return;

            if (existing is not null)
                _entries.Remove(existing);

            _entries.Insert(0, new SavedWifiCredential(
                Ssid: ssid,
                Passphrase: resolvedPass,
                Open: resolvedOpen,
                AutoConnect: autoConnect,
                Hidden: hidden || (existing?.Hidden ?? false),
                UpdatedUtc: DateTime.UtcNow));

            SaveLocked();
        }
    }

    public bool SetAutoConnect(string ssid, bool autoConnect)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return false;
        lock (_gate)
        {
            int idx = _entries.FindIndex(e => string.Equals(e.Ssid, ssid, StringComparison.Ordinal));
            if (idx < 0) return false;
            _entries[idx] = _entries[idx] with { AutoConnect = autoConnect, UpdatedUtc = DateTime.UtcNow };
            SaveLocked();
            return true;
        }
    }

    public bool Remove(string ssid)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return false;
        lock (_gate)
        {
            int removed = _entries.RemoveAll(e => string.Equals(e.Ssid, ssid, StringComparison.Ordinal));
            if (removed > 0) SaveLocked();
            return removed > 0;
        }
    }

    void Load()
    {
        lock (_gate)
        {
            _entries.Clear();
            try
            {
                if (!File.Exists(_filePath)) return;
                var protectedBytes = File.ReadAllBytes(_filePath);
                if (protectedBytes.Length == 0) return;
                var plainBytes = DpapiUnprotect(protectedBytes);
                if (plainBytes is null) return;
                var items = JsonSerializer.Deserialize<List<SavedWifiCredential>>(plainBytes, JsonOpts);
                if (items is not null)
                {
                    foreach (var item in items)
                    {
                        if (!string.IsNullOrWhiteSpace(item.Ssid))
                            _entries.Add(item);
                    }
                }
            }
            catch { }
        }
    }

    void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_entries, JsonOpts));
            var protectedBytes = DpapiProtect(json);
            if (protectedBytes is null) return;
            var tmp = _filePath + ".tmp";
            File.WriteAllBytes(tmp, protectedBytes);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch { }
    }

    const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr hMem);

    static byte[]? DpapiProtect(byte[] plain)
    {
        var inHandle = GCHandle.Alloc(plain, GCHandleType.Pinned);
        DataBlob outBlob = default;
        try
        {
            var inBlob = new DataBlob { cbData = plain.Length, pbData = inHandle.AddrOfPinnedObject() };
            if (!CryptProtectData(ref inBlob, "AiroSharePlayWifiVault", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                return null;
            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            inHandle.Free();
        }
    }

    static byte[]? DpapiUnprotect(byte[] cipher)
    {
        var inHandle = GCHandle.Alloc(cipher, GCHandleType.Pinned);
        DataBlob outBlob = default;
        try
        {
            var inBlob = new DataBlob { cbData = cipher.Length, pbData = inHandle.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                return null;
            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            inHandle.Free();
        }
    }
}
