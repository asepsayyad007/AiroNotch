using System.Text;

namespace AiroSharePlay.Core;

public sealed record BluetoothPartitionResult(
    IReadOnlyList<BluetoothDeviceItem> Permitted,
    IReadOnlyList<BluetoothDeviceItem> Denied);

/// <summary>
/// Enforces AiroNotch's custom app-only Bluetooth device profile and per-device permissions.
/// When StrictAppBluetoothProfileOnly is enabled (default), Windows-paired devices such as audio headsets
/// or unapproved phones cannot connect to, sync with, or appear inside the AiroNotch hub/notch unless
/// explicitly added and approved inside AiroNotch.
/// </summary>
public static class BluetoothAccessProfile
{
    public static string NormalizeKey(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return "";
        var cleaned = System.Text.RegularExpressions.Regex.Replace(
            rawName,
            @"\s*(Hands-Free\s*(AG)?\s*(Audio)?|Avrcp\s*Transport)$",
            "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var sb = new StringBuilder(cleaned.Length);
        foreach (char ch in cleaned)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    public static string GetProfileKey(ApprovedBluetoothDevice entry)
    {
        if (entry.BluetoothAddress != 0)
            return $"addr:{entry.BluetoothAddress:X12}";
        if (!string.IsNullOrWhiteSpace(entry.Id))
            return $"id:{entry.Id.Trim()}";
        return $"name:{NormalizeKey(entry.Name)}";
    }

    public static string GetProfileKey(string? id, string? name, ulong bluetoothAddress)
    {
        if (bluetoothAddress != 0)
            return $"addr:{bluetoothAddress:X12}";
        if (!string.IsNullOrWhiteSpace(id))
            return $"id:{id.Trim()}";
        return $"name:{NormalizeKey(name)}";
    }

    public static bool Matches(ApprovedBluetoothDevice entry, string? name, ulong bluetoothAddress, string? id)
    {
        if (entry.BluetoothAddress != 0 && bluetoothAddress != 0 &&
            entry.BluetoothAddress == bluetoothAddress)
            return true;

        if (!string.IsNullOrWhiteSpace(entry.Id) && !string.IsNullOrWhiteSpace(id) &&
            string.Equals(entry.Id.Trim(), id.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        var nkEntry = NormalizeKey(entry.Name);
        var nkDev = NormalizeKey(name);
        if (string.IsNullOrEmpty(nkEntry) || string.IsNullOrEmpty(nkDev) ||
            !string.Equals(nkEntry, nkDev, StringComparison.Ordinal))
            return false;

        // Dual-mode phones (especially iPhones) use a different BLE Random Private Address for ANCS/GATT
        // than their Classic BR/EDR MAC address. Allow BLE companion endpoints matching the approved device name;
        // only reject if both IDs explicitly identify distinct Classic BR/EDR adapters with different MACs.
        bool entryIsClassic = !string.IsNullOrWhiteSpace(entry.Id) &&
                              entry.Id.StartsWith("Bluetooth#", StringComparison.OrdinalIgnoreCase);
        bool devIsClassic = !string.IsNullOrWhiteSpace(id) &&
                            id.StartsWith("Bluetooth#", StringComparison.OrdinalIgnoreCase);
        if (entryIsClassic && devIsClassic && entry.BluetoothAddress != 0 && bluetoothAddress != 0)
            return false;

        return true;
    }

    public static ApprovedBluetoothDevice? FindMatch(
        IReadOnlyList<ApprovedBluetoothDevice>? approved,
        BluetoothDeviceItem dev) =>
        FindMatch(approved, dev.Name, dev.BluetoothAddress, dev.Id);

    public static ApprovedBluetoothDevice? FindMatch(
        IReadOnlyList<ApprovedBluetoothDevice>? approved,
        string? name,
        ulong bluetoothAddress,
        string? id)
    {
        if (approved is null || approved.Count == 0) return null;
        foreach (var entry in approved)
        {
            if (Matches(entry, name, bluetoothAddress, id))
                return entry;
        }
        return null;
    }

    public static bool IsDevicePermitted(
        AppSettings settings,
        string? name,
        ulong bluetoothAddress,
        string? id)
    {
        if (!settings.StrictAppBluetoothProfileOnly)
            return true;
        return FindMatch(settings.ApprovedBluetoothDevices, name, bluetoothAddress, id) is not null;
    }

    public static BluetoothPartitionResult Partition(
        AppSettings settings,
        IReadOnlyList<BluetoothDeviceItem>? connectedDevices)
    {
        if (connectedDevices is null || connectedDevices.Count == 0)
            return new BluetoothPartitionResult([], []);

        var permitted = new List<BluetoothDeviceItem>();
        var denied = new List<BluetoothDeviceItem>();

        foreach (var dev in connectedDevices)
        {
            if (!dev.Connected) continue;
            if (!settings.StrictAppBluetoothProfileOnly)
            {
                permitted.Add(dev);
                continue;
            }

            var match = FindMatch(settings.ApprovedBluetoothDevices, dev);
            if (match is null)
            {
                denied.Add(dev);
                continue;
            }

            var filtered = dev with
            {
                SupportsCalls = dev.SupportsCalls && match.AllowCalls,
                BatteryPercent = match.AllowMediaAndBattery ? dev.BatteryPercent : null,
                IsCharging = match.AllowMediaAndBattery && dev.IsCharging,
                ChargeDelta = match.AllowMediaAndBattery ? dev.ChargeDelta : 0,
                IsBatteryPending = match.AllowMediaAndBattery && dev.BatteryPercent is null && dev.IsBatteryPending,
            };
            permitted.Add(filtered);
        }

        return new BluetoothPartitionResult(permitted, denied);
    }

    public static ApprovedBluetoothDevice ApproveOrUpdate(
        List<ApprovedBluetoothDevice> list,
        string id,
        string name,
        string kind,
        ulong bluetoothAddress,
        bool isBle)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "Bluetooth Device" : name.Trim();
        var cleanKind = string.IsNullOrWhiteSpace(kind) ? "Phone" : kind.Trim();
        for (int i = 0; i < list.Count; i++)
        {
            if (Matches(list[i], cleanName, bluetoothAddress, id))
            {
                var updated = list[i] with
                {
                    Id = !string.IsNullOrWhiteSpace(id) ? id : list[i].Id,
                    Name = cleanName,
                    Kind = cleanKind,
                    BluetoothAddress = bluetoothAddress != 0 ? bluetoothAddress : list[i].BluetoothAddress,
                    IsBle = list[i].IsBle || isBle,
                };
                list[i] = updated;
                return updated;
            }
        }

        var added = new ApprovedBluetoothDevice(
            Id: id,
            Name: cleanName,
            Kind: cleanKind,
            BluetoothAddress: bluetoothAddress,
            IsBle: isBle,
            AutoConnect: true,
            AllowCalls: true,
            AllowMessagesAndContacts: true,
            AllowNotifications: true,
            AllowMediaAndBattery: true,
            AddedAtUtc: DateTimeOffset.UtcNow);
        list.Add(added);
        return added;
    }

    public static bool SetPermission(
        List<ApprovedBluetoothDevice> list,
        string profileKey,
        string permissionName,
        bool value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (!string.Equals(GetProfileKey(list[i]), profileKey, StringComparison.OrdinalIgnoreCase))
                continue;
            list[i] = permissionName switch
            {
                "auto" => list[i] with { AutoConnect = value },
                "calls" => list[i] with { AllowCalls = value },
                "messages" => list[i] with { AllowMessagesAndContacts = value },
                "notifications" => list[i] with { AllowNotifications = value },
                "media" => list[i] with { AllowMediaAndBattery = value },
                _ => list[i],
            };
            return true;
        }
        return false;
    }

    public static ApprovedBluetoothDevice? Remove(List<ApprovedBluetoothDevice> list, string profileKey)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (!string.Equals(GetProfileKey(list[i]), profileKey, StringComparison.OrdinalIgnoreCase))
                continue;
            var removed = list[i];
            list.RemoveAt(i);
            return removed;
        }
        return null;
    }

    public static ApprovedBluetoothDevice? SelectStartupTarget(AppSettings settings)
    {
        if (settings.ApprovedBluetoothDevices.Count > 0)
        {
            return settings.ApprovedBluetoothDevices
                .Where(d => d.AutoConnect && (!string.IsNullOrWhiteSpace(d.Name) || d.BluetoothAddress != 0))
                .OrderByDescending(d => string.Equals(d.Kind, "Phone", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => d.BluetoothAddress != 0)
                .FirstOrDefault();
        }

        // Strict app profile never falls back to legacy Windows-paired devices.
        if (settings.StrictAppBluetoothProfileOnly)
            return null;

        if (!string.IsNullOrWhiteSpace(settings.LastBluetoothName) &&
            (settings.LastBluetoothAddress != 0 || !string.IsNullOrWhiteSpace(settings.LastBluetoothId)))
        {
            return new ApprovedBluetoothDevice(
                settings.LastBluetoothId,
                settings.LastBluetoothName,
                settings.LastBluetoothKind,
                settings.LastBluetoothAddress,
                settings.LastBluetoothIsBle);
        }
        return null;
    }
}

/// <summary>
/// Filters transient Windows Classic/BLE teardown bounces when a phone turns Bluetooth off,
/// ensuring short-lived phantom reconnects never emit "Connected" or duplicate "Disconnected" notices.
/// </summary>
public sealed class BluetoothConnectionStabilityGate
{
    readonly object _gate = new();
    readonly HashSet<string> _confirmedKeys = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _generations = new(StringComparer.Ordinal);
    readonly Dictionary<string, DateTime> _lastDisconnectUtc = new(StringComparer.Ordinal);

    public void MarkConfirmed(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate)
        {
            _confirmedKeys.Add(key);
            _generations[key] = _generations.TryGetValue(key, out var g) ? g + 1 : 1;
        }
    }

    public int BeginConnect(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return 0;
        lock (_gate)
        {
            int next = _generations.TryGetValue(key, out var g) ? g + 1 : 1;
            _generations[key] = next;
            return next;
        }
    }

    public bool TryConfirm(string key, int generation)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_gate)
        {
            if (!_generations.TryGetValue(key, out var cur) || cur != generation)
                return false;
            return _confirmedKeys.Add(key);
        }
    }

    public bool RecordDisconnect(string key, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_gate)
        {
            _generations[key] = _generations.TryGetValue(key, out var g) ? g + 1 : 1;
            _lastDisconnectUtc[key] = utcNow ?? DateTime.UtcNow;
            return _confirmedKeys.Remove(key);
        }
    }

    public bool IsInPostDisconnectWindow(string key, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var now = utcNow ?? DateTime.UtcNow;
        lock (_gate)
        {
            return _lastDisconnectUtc.TryGetValue(key, out var last) &&
                   (now - last) < TimeSpan.FromSeconds(45);
        }
    }

    public int GetRequiredConfirmDwellMs(string key, bool hasLiveClassicOrGatt, DateTime? utcNow = null)
    {
        if (IsInPostDisconnectWindow(key, utcNow))
            return hasLiveClassicOrGatt ? 2200 : 5500;
        return 1800;
    }

    public bool IsConfirmed(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_gate) return _confirmedKeys.Contains(key);
    }
}
