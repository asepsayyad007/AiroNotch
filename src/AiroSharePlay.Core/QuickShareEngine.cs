using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace AiroSharePlay.Core;

/// <summary>
/// Manages the native Rust Google Quick Share daemon (<c>airoshareplay-quickshare.exe</c>)
/// over standard Wi-Fi/Ethernet LAN (mDNS + UKEY2 TCP). Zero admin or AWDL driver required.
/// </summary>
public sealed class QuickShareEngine : IDisposable
{
    Process? _process;
    QuickShareBluetooth? _bt;
    string _deviceName = Environment.MachineName;
    bool _lookingRequested;
    int _btRxPort;
    readonly object _stdinLock = new();
    volatile bool _retiring;

    public bool Running => _process is { HasExited: false };
    public bool IsBluetoothConfigured => _bt?.HasConfiguredRxPort ?? false;
    public string ActiveNetworkSignature { get; private set; } = "";
    public int ActivePort { get; private set; } = 49495;

    public event Action<Process, JsonObject>? Event;
    public event Action<string>? Log;

    public bool IsCurrent(Process proc) => !_retiring && ReferenceEquals(_process, proc);

    /// <summary>Returns active LAN IPv4 address/prefix pairs suitable for Quick Share mDNS.</summary>
    public static IReadOnlyList<string> GetLanAddressSpecs() =>
        LanNetworkHelper.GetLanAddresses()
            .Select(a => $"{a.Address}/{a.PrefixLength}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public static string GetLanNetworkSignature()
    {
        var list = GetLanAddressSpecs().OrderBy(x => x, StringComparer.Ordinal).ToArray();
        return string.Join(",", list);
    }

    public async Task StartAsync(AppSettings s)
    {
        var exe = RuntimeLocator.FindQuickShareExe()
            ?? throw new FileNotFoundException("airoshareplay-quickshare.exe not found");
        Directory.CreateDirectory(s.SaveFolder);
        _deviceName = string.IsNullOrWhiteSpace(s.DeviceName) ? Environment.MachineName : s.DeviceName.Trim();
        _bt ??= new QuickShareBluetooth(
            peer => ReportBlePeer(peer),
            () => Rescan(),
            msg => Log?.Invoke(msg));

        var specs = GetLanAddressSpecs();
        for (int attempt = 0; attempt < 6 && specs.Count == 0; attempt++)
        {
            await Task.Delay(700);
            specs = GetLanAddressSpecs();
        }
        ActiveNetworkSignature = string.Join(",", specs.OrderBy(x => x, StringComparer.Ordinal));
        ActivePort = s.QuickSharePort;

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.ArgumentList.Add("--name");
        psi.ArgumentList.Add(s.DeviceName);
        psi.ArgumentList.Add("--folder");
        psi.ArgumentList.Add(s.SaveFolder);
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(s.QuickSharePort.ToString());
        if (specs.Count > 0)
        {
            psi.ArgumentList.Add("--address");
            psi.ArgumentList.Add(string.Join(",", specs));
        }

        Log?.Invoke($"Starting Google Quick Share engine (native Rust): {exe} (LAN={string.Join(", ", specs)})");
        var proc = await Task.Run(() => Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start Quick Share engine"));
        _process = proc;
        _retiring = false;
        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            try
            {
                if (JsonNode.Parse(e.Data) is JsonObject o)
                {
                    HandleInternalEvent(o);
                    Event?.Invoke(proc, o);
                }
            }
            catch (System.Text.Json.JsonException)
            {
                Log?.Invoke(e.Data);
            }
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) Log?.Invoke(e.Data);
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
    }

    bool Send(JsonObject command)
    {
        var proc = _process;
        if (!Running || proc is null) return false;
        try
        {
            var line = command.ToJsonString();
            lock (_stdinLock)
            {
                if (!Running) return false;
                proc.StandardInput.WriteLine(line);
                proc.StandardInput.Flush();
            }
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    void HandleInternalEvent(JsonObject o)
    {
        var ev = (string?)o["event"];
        if (ev == "ready" && _bt is not null)
        {
            Send(new JsonObject
            {
                ["do"] = "config",
                ["values"] = new JsonObject
                {
                    ["btProxyPort"] = _bt.ProxyPort,
                    ["btProxyToken"] = _bt.ProxyToken,
                },
            });
        }
        else if (ev == "bt_ready" && _bt is not null)
        {
            int port = o["port"]?.GetValue<int>() ?? 0;
            if (port > 0) _btRxPort = port;
            var hex = (string?)o["endpoint_id"] ?? "";
            byte[]? ep = null;
            try { if (hex.Length == 8) ep = Convert.FromHexString(hex); } catch { }
            _bt.Configure(true, _deviceName, ep, port > 0 ? port : null);
            _bt.SetDiscoverable(true);
            Log?.Invoke($"Quick Share Bluetooth GATT/RFCOMM ready (rxPort={port}, endpoint={hex})");
        }
    }

    void ReportBlePeer(QuickShareBluetooth.BlePeer peer)
    {
        Send(new JsonObject
        {
            ["do"] = "ble_peer",
            ["id"] = peer.EndpointIdHex,
            ["name"] = peer.Name,
            ["type"] = peer.DeviceType,
            ["mac"] = peer.BtMac,
        });
    }

    public void Look(bool on)
    {
        _lookingRequested = on;
        _bt?.SetLooking(on);
        Send(new JsonObject { ["do"] = "look", ["on"] = on });
    }

    public void SetBluetoothPausedForPairing(bool paused)
    {
        if (_bt is null) return;
        _bt.SetRadioYield(paused);
        if (!paused && Running)
        {
            _bt.Configure(true, _deviceName, pyBtRxPort: _btRxPort > 0 ? _btRxPort : null);
            _bt.SetLooking(_lookingRequested);
        }
    }
    public void Rescan() => Send(new JsonObject { ["do"] = "rescan" });
    public bool Answer(string id, bool accept) => Send(new JsonObject { ["do"] = "answer", ["id"] = id, ["accept"] = accept });
    public void Cancel(string id) => Send(new JsonObject { ["do"] = "cancel", ["id"] = id });

    public bool SendFiles(string id, string peer, IEnumerable<string> files)
    {
        var arr = new JsonArray();
        foreach (var f in files) arr.Add(f);
        return Send(new JsonObject { ["do"] = "send", ["id"] = id, ["peer"] = peer, ["files"] = arr });
    }

    public bool SendUrls(string id, string peer, IEnumerable<string> urls)
    {
        var arr = new JsonArray();
        foreach (var u in urls) arr.Add(u);
        return Send(new JsonObject { ["do"] = "send_urls", ["id"] = id, ["peer"] = peer, ["urls"] = arr });
    }

    public async Task<bool> StopAsync()
    {
        _btRxPort = 0;
        _bt?.SetLooking(false);
        _bt?.Configure(false, _deviceName, pyBtRxPort: 0);
        if (_process is not { } proc) return false;
        _retiring = true;
        await Task.Run(() =>
        {
            if (proc.HasExited) return;
            try { proc.StandardInput.WriteLine("""{"do":"quit"}"""); proc.StandardInput.Flush(); } catch (Exception) { }
            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(); } catch (Exception) { }
                proc.WaitForExit(1500);
            }
        });
        proc.Dispose();
        _process = null;
        return true;
    }

    public void Dispose()
    {
        _ = StopAsync();
        try { _bt?.Dispose(); } catch { }
        _bt = null;
    }
}
