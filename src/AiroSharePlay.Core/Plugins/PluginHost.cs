using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AiroSharePlay.Core.Plugins;

/// <summary>
/// Discovers, validates, installs, and supervises NPP-User v3 JSON-Lines stdio plugins
/// (supporting OEM protocols like Xiaomi / Huawei / realme, Bluetooth OBEX, and custom core modules).
/// </summary>
public sealed class PluginHost : IDisposable
{
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    readonly object _gate = new();
    readonly Dictionary<string, LoadedPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
    readonly string _userPluginsDir;
    readonly string _dataRootDir;
    bool _disposed;

    public PluginHost(string? userPluginsDir = null, string? dataRootDir = null)
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AiroSharePlay");
        _userPluginsDir = string.IsNullOrWhiteSpace(userPluginsDir)
            ? Path.Combine(appData, "plugins")
            : userPluginsDir;
        _dataRootDir = string.IsNullOrWhiteSpace(dataRootDir)
            ? Path.Combine(appData, "plugin-data")
            : dataRootDir;
    }

    public string UserPluginsDir => _userPluginsDir;

    public event Action<string>? Log;
    public event Action? PluginsChanged;
    public event Action<PluginPeerRecord>? PeerDiscovered;
    public event Action<string, string>? PeerRemoved; // pluginId, peerId
    public event Action<PluginOfferRecord>? IncomingOffer;
    public event Action<PluginTransferProgress>? TransferUpdated;
    public event Action<PluginCallRecord>? CallUpdated;
    public event Action<string, string>? NotifyRequested; // title, body
    public Func<string?>? OnClipboardGet;
    public Action<string>? OnClipboardSet;
    public Action<string>? OnOpenUrl;

    sealed class LoadedPlugin
    {
        public required PluginManifest Manifest { get; init; }
        public required string InstallDir { get; init; }
        public required bool IsBuiltIn { get; init; }
        public bool Enabled { get; set; }
        public PluginState State { get; set; } = PluginState.Disabled;
        public string Error { get; set; } = "";
        public Process? Proc { get; set; }
        public StreamWriter? Stdin { get; set; }
        public readonly object WriteGate = new();
        public readonly ConcurrentDictionary<string, PluginPeerRecord> Peers = new(StringComparer.OrdinalIgnoreCase);
    }

    public static string? FindBuiltInPluginsDir()
    {
        foreach (var root in new[]
        {
            AppContext.BaseDirectory,
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")),
            Directory.GetCurrentDirectory()
        })
        {
            foreach (var candidate in new[]
            {
                Path.Combine(root, "engines", "plugins"),
                Path.Combine(root, "dist", "engines", "plugins"),
                Path.Combine(root, "src", "engines", "plugins"),
                Path.Combine(root, "AiroSharePlay", "src", "engines", "plugins")
            })
            {
                if (Directory.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    public void ReloadCatalog(AppSettings settings)
    {
        var enabledSet = new HashSet<string>(settings.EnabledPluginIds ?? [], StringComparer.OrdinalIgnoreCase);
        var discovered = new Dictionary<string, (PluginManifest Manifest, string Dir, bool BuiltIn)>(StringComparer.OrdinalIgnoreCase);

        if (FindBuiltInPluginsDir() is { } builtInDir)
            ScanDirectory(builtInDir, isBuiltIn: true, discovered);

        try { Directory.CreateDirectory(_userPluginsDir); } catch { }
        if (Directory.Exists(_userPluginsDir))
            ScanDirectory(_userPluginsDir, isBuiltIn: false, discovered);

        List<string> toStop = [];
        lock (_gate)
        {
            foreach (var existingId in _plugins.Keys.ToList())
            {
                if (!discovered.ContainsKey(existingId))
                    toStop.Add(existingId);
            }
        }
        foreach (var id in toStop)
            StopAndRemove(id);

        lock (_gate)
        {
            foreach (var (id, item) in discovered)
            {
                bool isEnabled = enabledSet.Contains(id);
                if (_plugins.TryGetValue(id, out var existing))
                {
                    existing.Enabled = isEnabled;
                    if (!isEnabled && existing.State is PluginState.Running or PluginState.Starting)
                        StopLocked(existing);
                    else if (!isEnabled)
                        existing.State = PluginState.Disabled;
                    else if (existing.State == PluginState.Disabled)
                        existing.State = PluginState.Stopped;
                }
                else
                {
                    _plugins[id] = new LoadedPlugin
                    {
                        Manifest = item.Manifest,
                        InstallDir = item.Dir,
                        IsBuiltIn = item.BuiltIn,
                        Enabled = isEnabled,
                        State = isEnabled ? PluginState.Stopped : PluginState.Disabled
                    };
                }
            }
        }
        PluginsChanged?.Invoke();
    }

    static void ScanDirectory(
        string parentDir,
        bool isBuiltIn,
        Dictionary<string, (PluginManifest Manifest, string Dir, bool BuiltIn)> target)
    {
        foreach (var dir in Directory.GetDirectories(parentDir))
        {
            var manifestPath = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifestPath)) continue;
            try
            {
                var json = File.ReadAllText(manifestPath, Encoding.UTF8);
                var manifest = JsonSerializer.Deserialize<PluginManifest>(json, JsonOpts);
                if (manifest is null) continue;
                var cleanId = PluginManifest.SanitizeId(manifest.Id);
                if (string.IsNullOrEmpty(cleanId) || string.IsNullOrWhiteSpace(manifest.Name) || string.IsNullOrWhiteSpace(manifest.Executable))
                    continue;
                manifest.Id = cleanId;
                target[cleanId] = (manifest, dir, isBuiltIn);
            }
            catch { }
        }
    }

    public IReadOnlyList<PluginRuntimeInfo> ListPlugins()
    {
        lock (_gate)
        {
            return _plugins.Values
                .OrderBy(p => p.IsBuiltIn ? 0 : 1)
                .ThenBy(p => p.Manifest.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => new PluginRuntimeInfo(
                    p.Manifest.Id,
                    p.Manifest.Name,
                    p.Manifest.Version,
                    p.Manifest.Author,
                    p.Manifest.Description,
                    p.Manifest.Category,
                    p.Manifest.Brands.ToArray(),
                    p.InstallDir,
                    p.IsBuiltIn,
                    p.Enabled,
                    p.State,
                    p.Error,
                    p.Peers.Count,
                    p.Manifest.SettingsSchema.ToArray()))
                .ToArray();
        }
    }

    public IReadOnlyList<PluginPeerRecord> GetAllPeers()
    {
        lock (_gate)
        {
            return _plugins.Values.SelectMany(p => p.Peers.Values).ToArray();
        }
    }

    public (bool Ok, string Message, PluginManifest? Manifest) InstallFromFolderOrZip(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return (false, "Select a plugin folder or .zip file.", null);

        string tempExtract = "";
        try
        {
            string sourceRoot = sourcePath;
            if (File.Exists(sourcePath) && sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                tempExtract = Path.Combine(Path.GetTempPath(), $"aironotch-plugin-{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempExtract);
                ZipFile.ExtractToDirectory(sourcePath, tempExtract, overwriteFiles: true);
                if (File.Exists(Path.Combine(tempExtract, "plugin.json")))
                {
                    sourceRoot = tempExtract;
                }
                else
                {
                    var nested = Directory.GetDirectories(tempExtract)
                        .FirstOrDefault(d => File.Exists(Path.Combine(d, "plugin.json")));
                    if (nested is null)
                        return (false, "Zip archive does not contain plugin.json.", null);
                    sourceRoot = nested;
                }
            }
            else if (!Directory.Exists(sourcePath))
            {
                return (false, "Plugin path does not exist.", null);
            }

            var manifestPath = Path.Combine(sourceRoot, "plugin.json");
            if (!File.Exists(manifestPath))
                return (false, "Selected folder does not contain plugin.json.", null);

            var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath, Encoding.UTF8), JsonOpts);
            if (manifest is null)
                return (false, "Invalid plugin.json.", null);

            var cleanId = PluginManifest.SanitizeId(manifest.Id);
            if (string.IsNullOrEmpty(cleanId) || string.IsNullOrWhiteSpace(manifest.Name) || string.IsNullOrWhiteSpace(manifest.Executable))
                return (false, "plugin.json must define id, name, and executable.", null);
            manifest.Id = cleanId;

            var exeFull = Path.GetFullPath(Path.Combine(sourceRoot, manifest.Executable));
            var rootFull = Path.GetFullPath(sourceRoot);
            if (!exeFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(exeFull))
                return (false, $"Plugin executable not found: {manifest.Executable}", null);

            StopAndRemove(cleanId);
            Directory.CreateDirectory(_userPluginsDir);
            var destDir = Path.Combine(_userPluginsDir, cleanId);
            if (Directory.Exists(destDir))
                Directory.Delete(destDir, recursive: true);
            CopyDirectory(sourceRoot, destDir);
            return (true, $"Installed {manifest.Name} ({manifest.Version})", manifest);
        }
        catch (Exception ex)
        {
            return (false, $"Install failed: {ex.Message}", null);
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempExtract))
            {
                try { Directory.Delete(tempExtract, true); } catch { }
            }
        }
    }

    public bool UninstallPlugin(string pluginId)
    {
        var cleanId = PluginManifest.SanitizeId(pluginId);
        LoadedPlugin? target;
        lock (_gate)
        {
            _plugins.TryGetValue(cleanId, out target);
        }
        if (target is null || target.IsBuiltIn) return false;
        StopAndRemove(cleanId);
        try
        {
            if (Directory.Exists(target.InstallDir))
                Directory.Delete(target.InstallDir, recursive: true);
        }
        catch { }
        PluginsChanged?.Invoke();
        return true;
    }

    public void StartEnabledPlugins(AppSettings settings, string lanAddress = "", int prefix = 24)
    {
        ReloadCatalog(settings);
        List<LoadedPlugin> toStart;
        lock (_gate)
        {
            toStart = _plugins.Values.Where(p => p.Enabled && p.State is PluginState.Stopped or PluginState.Error).ToList();
        }
        foreach (var p in toStart)
            StartPlugin(p, settings, lanAddress, prefix);
    }

    public void SetPluginEnabled(string pluginId, bool enabled, AppSettings settings, string lanAddress = "", int prefix = 24)
    {
        var cleanId = PluginManifest.SanitizeId(pluginId);
        LoadedPlugin? p;
        lock (_gate)
        {
            if (!_plugins.TryGetValue(cleanId, out p)) return;
            p.Enabled = enabled;
        }
        if (enabled)
            StartPlugin(p, settings, lanAddress, prefix);
        else
        {
            lock (_gate) StopLocked(p);
            PluginsChanged?.Invoke();
        }
    }

    void StartPlugin(LoadedPlugin p, AppSettings settings, string lanAddress, int prefix)
    {
        lock (_gate)
        {
            if (_disposed || !p.Enabled) return;
            if (p.State is PluginState.Running or PluginState.Starting && p.Proc is { HasExited: false })
                return;
            StopLocked(p);
            p.State = PluginState.Starting;
            p.Error = "";
        }
        PluginsChanged?.Invoke();

        try
        {
            var entryPath = Path.GetFullPath(Path.Combine(p.InstallDir, p.Manifest.Executable));
            var installFull = Path.GetFullPath(p.InstallDir);
            if (!entryPath.StartsWith(installFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(entryPath))
                throw new FileNotFoundException($"Plugin executable missing: {p.Manifest.Executable}");

            var dataDir = Path.Combine(_dataRootDir, p.Manifest.Id);
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(settings.SaveFolder);

            var argList = new List<string>();
            string fileName;
            if (entryPath.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                fileName = RuntimeLocator.FindPython() ?? "python";
                argList.Add("-u");
                argList.Add(entryPath);
            }
            else if (entryPath.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                fileName = "powershell.exe";
                argList.AddRange(["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", entryPath]);
            }
            else
            {
                fileName = entryPath;
            }

            argList.AddRange(["--address", string.IsNullOrWhiteSpace(lanAddress) ? "0.0.0.0" : lanAddress]);
            argList.AddRange(["--prefix", prefix.ToString()]);
            argList.AddRange(["--name", settings.DeviceName]);
            argList.AddRange(["--folder", settings.SaveFolder]);
            argList.AddRange(["--data", dataDir]);
            if (p.Manifest.Args is { Count: > 0 })
                argList.AddRange(p.Manifest.Args);

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = p.InstallDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var a in argList) psi.ArgumentList.Add(a);

            var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start plugin process.");
            lock (_gate)
            {
                p.Proc = proc;
                p.Stdin = proc.StandardInput;
                p.State = PluginState.Running;
            }

            if (settings.PluginConfigs.TryGetValue(p.Manifest.Id, out var cfg) && cfg.Count > 0)
                SendCommand(p, new { cmd = "config", values = cfg });

            _ = Task.Run(() => ReadStdoutLoopAsync(p, proc));
            _ = Task.Run(() => ReadStderrLoopAsync(p, proc));
            PluginsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                p.State = PluginState.Error;
                p.Error = ex.Message;
            }
            Log?.Invoke($"[{p.Manifest.Id}] start error: {ex.Message}");
            PluginsChanged?.Invoke();
        }
    }

    async Task ReadStdoutLoopAsync(LoadedPlugin p, Process proc)
    {
        try
        {
            while (!proc.StandardOutput.EndOfStream)
            {
                var line = await proc.StandardOutput.ReadLineAsync();
                if (line is null) break;
                line = line.Trim();
                if (line.Length == 0) continue;
                HandlePluginMessage(p, line);
            }
        }
        catch { }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(p.Proc, proc))
                {
                    foreach (var peerId in p.Peers.Keys.ToArray())
                    {
                        if (p.Peers.TryRemove(peerId, out _))
                            PeerRemoved?.Invoke(p.Manifest.Id, peerId);
                    }
                    p.Proc = null;
                    p.Stdin = null;
                    p.State = p.Enabled ? PluginState.Stopped : PluginState.Disabled;
                }
            }
            PluginsChanged?.Invoke();
        }
    }

    async Task ReadStderrLoopAsync(LoadedPlugin p, Process proc)
    {
        try
        {
            while (!proc.StandardError.EndOfStream)
            {
                var line = await proc.StandardError.ReadLineAsync();
                if (line is null) break;
                if (!string.IsNullOrWhiteSpace(line))
                    Log?.Invoke($"[{p.Manifest.Id}] {line}");
            }
        }
        catch { }
    }

    void HandlePluginMessage(LoadedPlugin p, string jsonLine)
    {
        try
        {
            if (JsonNode.Parse(jsonLine) is not JsonObject obj) return;

            // RPC request from plugin (nekodrop-plugin-sdk style)
            if (obj["rpc"] is not null || obj["method"] is not null)
            {
                HandlePluginRpc(p, obj);
                return;
            }

            var kind = ((string?)obj["event"] ?? (string?)obj["type"] ?? "").Trim().ToLowerInvariant();
            switch (kind)
            {
                case "peer":
                {
                    var peerId = (string?)obj["id"] ?? (string?)obj["peer"] ?? "";
                    if (string.IsNullOrWhiteSpace(peerId)) break;
                    var name = (string?)obj["name"] ?? peerId;
                    var brand = (string?)obj["brand"] ?? p.Manifest.Brands.FirstOrDefault() ?? p.Manifest.Name;
                    var model = (string?)obj["model"] ?? brand;
                    var addr = (string?)obj["address"] ?? "";
                    var rec = new PluginPeerRecord(p.Manifest.Id, peerId, name, brand, model, addr);
                    p.Peers[peerId] = rec;
                    PeerDiscovered?.Invoke(rec);
                    break;
                }
                case "remove_peer":
                {
                    var peerId = (string?)obj["id"] ?? (string?)obj["peer"] ?? "";
                    if (!string.IsNullOrWhiteSpace(peerId) && p.Peers.TryRemove(peerId, out _))
                        PeerRemoved?.Invoke(p.Manifest.Id, peerId);
                    break;
                }
                case "offer":
                case "incoming":
                {
                    var offerId = (string?)obj["id"] ?? Guid.NewGuid().ToString("N");
                    var sender = (string?)obj["sender"] ?? (string?)obj["peer"] ?? p.Manifest.Name;
                    var brand = (string?)obj["brand"] ?? p.Manifest.Brands.FirstOrDefault() ?? p.Manifest.Name;
                    var total = (long?)obj["totalBytes"] ?? (long?)obj["bytes"] ?? 0;
                    var files = (obj["files"] as JsonArray)?.Select(x => (string?)x ?? "").Where(x => x.Length > 0).ToArray() ?? [];
                    IncomingOffer?.Invoke(new PluginOfferRecord(p.Manifest.Id, offerId, sender, brand, files, total));
                    break;
                }
                case "progress":
                case "done":
                case "error":
                {
                    var id = (string?)obj["id"] ?? "";
                    var peer = (string?)obj["peer"] ?? "";
                    long sent = (long?)obj["sent"] ?? 0;
                    long total = (long?)obj["total"] ?? 0;
                    bool done = kind is "done" or "error";
                    bool ok = kind != "error";
                    var msg = (string?)obj["message"] ?? (string?)obj["error"] ?? (done ? (ok ? "Delivered" : "Failed") : "Transferring...");
                    var folder = (string?)obj["folder"];
                    TransferUpdated?.Invoke(new PluginTransferProgress(p.Manifest.Id, id, peer, sent, total, done, ok, msg, folder));
                    break;
                }
                case "call":
                case "incoming_call":
                case "outgoing_call":
                case "call_active":
                case "call_ended":
                {
                    var callId = (string?)obj["id"] ?? "bt-call";
                    var caller = (string?)obj["caller"] ?? (string?)obj["name"] ?? "Mobile Call";
                    var number = (string?)obj["number"] ?? (string?)obj["phone"] ?? "";
                    var dev = (string?)obj["device"] ?? p.Manifest.Name;
                    bool muted = (bool?)obj["muted"] ?? false;
                    var rawState = ((string?)obj["state"] ?? kind).ToLowerInvariant();
                    var state = rawState switch
                    {
                        "incoming" or "incoming_call" or "ringing" => PluginCallState.Incoming,
                        "outgoing" or "outgoing_call" or "dialing" => PluginCallState.Outgoing,
                        "active" or "call_active" or "connected" => PluginCallState.Active,
                        _ => PluginCallState.Idle
                    };
                    CallUpdated?.Invoke(new PluginCallRecord(p.Manifest.Id, callId, caller, number, dev, state, muted, DateTimeOffset.UtcNow));
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke($"[{p.Manifest.Id}] bad json: {ex.Message}");
        }
    }

    void HandlePluginRpc(LoadedPlugin p, JsonObject obj)
    {
        long seq = (long?)obj["seq"] ?? (long?)obj["rpc"] ?? 0;
        var method = ((string?)obj["method"] ?? "").Trim().ToLowerInvariant();
        var args = obj["params"] as JsonObject ?? obj["args"] as JsonObject;
        bool ok = true;
        object? result = null;

        switch (method)
        {
            case "notify":
                var title = (string?)args?["title"] ?? p.Manifest.Name;
                var body = (string?)args?["body"] ?? (string?)args?["message"] ?? "";
                NotifyRequested?.Invoke(title, body);
                break;
            case "clipboard_get":
                result = OnClipboardGet?.Invoke() ?? "";
                break;
            case "clipboard_set":
                var txt = (string?)args?["text"] ?? "";
                if (!string.IsNullOrEmpty(txt)) OnClipboardSet?.Invoke(txt);
                break;
            case "open_url":
                var url = (string?)args?["url"] ?? "";
                if (!string.IsNullOrWhiteSpace(url)) OnOpenUrl?.Invoke(url);
                break;
            case "log":
                Log?.Invoke($"[{p.Manifest.Id}] {(string?)args?["message"]}");
                break;
            default:
                ok = false;
                break;
        }

        if (seq > 0)
            SendCommand(p, new { rpc_reply = seq, ok, result });
    }

    public void SendLookAll(bool on)
    {
        List<LoadedPlugin> running;
        lock (_gate) running = _plugins.Values.Where(p => p.State == PluginState.Running).ToList();
        foreach (var p in running) SendCommand(p, new { cmd = "look", on });
    }

    public void UpdateNetworkAll(string address, int prefix = 24)
    {
        List<LoadedPlugin> running;
        lock (_gate) running = _plugins.Values.Where(p => p.State == PluginState.Running).ToList();
        foreach (var p in running) SendCommand(p, new { cmd = "network", address, prefix });
    }

    public string SendFiles(string pluginId, string peerId, IReadOnlyList<string> files)
    {
        var transferId = $"plg-{Guid.NewGuid():N}";
        LoadedPlugin? p;
        lock (_gate) _plugins.TryGetValue(PluginManifest.SanitizeId(pluginId), out p);
        if (p is null || p.State != PluginState.Running)
            return "";
        SendCommand(p, new { cmd = "send", id = transferId, peer = peerId, files });
        return transferId;
    }

    public void AnswerOffer(string pluginId, string offerId, bool accept)
    {
        LoadedPlugin? p;
        lock (_gate) _plugins.TryGetValue(PluginManifest.SanitizeId(pluginId), out p);
        if (p is not null && p.State == PluginState.Running)
            SendCommand(p, new { cmd = "answer", id = offerId, accept });
    }

    public void CancelTransfer(string pluginId, string transferId)
    {
        LoadedPlugin? p;
        lock (_gate) _plugins.TryGetValue(PluginManifest.SanitizeId(pluginId), out p);
        if (p is not null && p.State == PluginState.Running)
            SendCommand(p, new { cmd = "cancel", id = transferId });
    }

    public bool SendCallCommand(string pluginId, string cmdName, string callId, string? number = null, bool? muted = null)
    {
        LoadedPlugin? p;
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(pluginId))
                _plugins.TryGetValue(PluginManifest.SanitizeId(pluginId), out p);
            else
                p = _plugins.Values.FirstOrDefault(x => x.State == PluginState.Running &&
                    string.Equals(x.Manifest.Category, "bluetooth", StringComparison.OrdinalIgnoreCase));
        }
        if (p is null || p.State != PluginState.Running) return false;
        SendCommand(p, new { cmd = cmdName, id = callId, number, muted });
        return true;
    }

    static void SendCommand(LoadedPlugin p, object payload)
    {
        try
        {
            var json = JsonSerializer.Serialize(payload);
            lock (p.WriteGate)
            {
                p.Stdin?.WriteLine(json);
                p.Stdin?.Flush();
            }
        }
        catch { }
    }

    void StopAndRemove(string pluginId)
    {
        LoadedPlugin? p;
        lock (_gate)
        {
            if (_plugins.TryGetValue(pluginId, out p))
            {
                StopLocked(p);
                _plugins.Remove(pluginId);
            }
        }
    }

    void StopLocked(LoadedPlugin p)
    {
        foreach (var peerId in p.Peers.Keys.ToArray())
        {
            if (p.Peers.TryRemove(peerId, out _))
                PeerRemoved?.Invoke(p.Manifest.Id, peerId);
        }
        if (p.Proc is { } proc)
        {
            try
            {
                if (!proc.HasExited)
                {
                    SendCommand(p, new { cmd = "quit" });
                    if (!proc.WaitForExit(500))
                        proc.Kill(entireProcessTree: true);
                }
            }
            catch { }
            try { proc.Dispose(); } catch { }
        }
        p.Proc = null;
        p.Stdin = null;
        p.State = p.Enabled ? PluginState.Stopped : PluginState.Disabled;
    }

    static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (var sub in Directory.GetDirectories(sourceDir))
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var p in _plugins.Values)
                StopLocked(p);
            _plugins.Clear();
        }
    }
}
