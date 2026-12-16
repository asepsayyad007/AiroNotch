using System.Text.Json.Serialization;

namespace AiroSharePlay.Core.Plugins;

public enum PluginState
{
    Disabled,
    Stopped,
    Starting,
    Running,
    Error
}

public sealed class PluginSettingField
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "string"; // string | bool | int

    [JsonPropertyName("defaultValue")]
    public string DefaultValue { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";
}

public sealed class PluginManifest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "0.1.0";

    [JsonPropertyName("author")]
    public string Author { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("category")]
    public string Category { get; set; } = "sharing"; // sharing | bluetooth | mirroring | utility

    [JsonPropertyName("brands")]
    public List<string> Brands { get; set; } = [];

    [JsonPropertyName("executable")]
    public string Executable { get; set; } = "";

    [JsonPropertyName("args")]
    public List<string> Args { get; set; } = [];

    [JsonPropertyName("requiresLan")]
    public bool RequiresLan { get; set; } = true;

    [JsonPropertyName("requiresBluetooth")]
    public bool RequiresBluetooth { get; set; }

    [JsonPropertyName("supportsSend")]
    public bool SupportsSend { get; set; } = true;

    [JsonPropertyName("supportsReceive")]
    public bool SupportsReceive { get; set; } = true;

    [JsonPropertyName("settingsSchema")]
    public List<PluginSettingField> SettingsSchema { get; set; } = [];

    public static string SanitizeId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char ch in raw.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.')
                sb.Append(ch);
        }
        return sb.ToString().Trim('.');
    }
}

public sealed record PluginRuntimeInfo(
    string Id,
    string Name,
    string Version,
    string Author,
    string Description,
    string Category,
    IReadOnlyList<string> Brands,
    string InstallPath,
    bool IsBuiltIn,
    bool Enabled,
    PluginState State,
    string Error,
    int PeerCount,
    IReadOnlyList<PluginSettingField> SettingsSchema);

public sealed record PluginPeerRecord(
    string PluginId,
    string PeerId,
    string Name,
    string Brand,
    string Model,
    string Address);

public sealed record PluginOfferRecord(
    string PluginId,
    string OfferId,
    string SenderName,
    string Brand,
    IReadOnlyList<string> Files,
    long TotalBytes);

public sealed record PluginTransferProgress(
    string PluginId,
    string TransferId,
    string PeerId,
    long SentBytes,
    long TotalBytes,
    bool Completed,
    bool Ok,
    string Message,
    string? SavedFolder = null);

public enum PluginCallState
{
    Idle,
    Incoming,
    Outgoing,
    Active
}

public sealed record PluginCallRecord(
    string PluginId,
    string CallId,
    string CallerName,
    string PhoneNumber,
    string DeviceName,
    PluginCallState State,
    bool Muted,
    DateTimeOffset StartedAtUtc,
    bool IsSilent = false);
