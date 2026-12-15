namespace AiroSharePlay.DynamicIsland;

public enum IslandDisplayMode
{
    Compact,
    Expanded,
    IncomingOffer,
    OutgoingTransfer,
    DeviceFoundToast,
    ClipboardNotice,
    DropTarget,
}

public sealed record IslandPeerItem(
    string Id,
    string Name,
    string Subtitle,
    bool Busy,
    double Progress,
    string Status,
    bool IsWaitingResponse,
    bool ShowProgress,
    string Protocol = "airdrop")
{
    public bool IsQuickShare => string.Equals(Protocol, "quickshare", StringComparison.OrdinalIgnoreCase);
    public string DeviceKindLabel => IsQuickShare ? "Android" : "Apple";
    public string ProtocolTag => IsQuickShare ? "Android" : "Apple";
    public string TooltipText => IsQuickShare
        ? $"{Name} · Android Device (Google Quick Share)"
        : $"{Name} · Apple Device (AirDrop)";
}

public sealed record IslandOfferItem(
    string Id,
    string Sender,
    string Summary,
    string Status,
    double Progress,
    bool IsPendingDecision,
    bool IsActive,
    bool IsCompleted,
    string SavedFolder,
    string Protocol = "airdrop")
{
    public bool IsQuickShare => string.Equals(Protocol, "quickshare", StringComparison.OrdinalIgnoreCase);
}

public enum IslandHubTab
{
    Drop,
    Wifi,
    Clipboard,
    Mirror,
    Media,
    Tools,
    About,
}

public sealed record IslandWifiNetworkItem(
    string Ssid,
    int Dbm,
    string BarsGlyph,
    string Security,
    string SecurityText,
    bool Open,
    bool Saved,
    bool Auto,
    bool Connected);

public sealed record IslandKnownNetworkItem(
    string Ssid,
    bool Auto,
    bool Hidden,
    bool Connected);

public sealed record IslandWifiSnapshot(
    string Radio,
    string Mode,
    string EffectiveMode,
    string ConcurrentFallback,
    bool StationRetained,
    string Ssid,
    string WifiStatus,
    string SecurityText,
    string IpAddress,
    string Gateway,
    bool Scanning,
    string WifiError,
    bool CardCannotKeepWifi,
    IReadOnlyList<IslandWifiNetworkItem> Networks,
    IReadOnlyList<IslandKnownNetworkItem> KnownNetworks,
    string? PasswordPromptSsid = null);

public sealed record IslandCapabilityBadge(
    string Id,
    string Name,
    string StatusText,
    bool IsSupported,
    bool IsLimited,
    string Detail);

public sealed record IslandMediaInfo(
    bool IsPlaying,
    string Title,
    string AppName,
    int VolumePercent = 100,
    bool IsMuted = false);

public sealed record IslandClipboardEntry(
    string Id,
    string Source,
    string Kind,
    string Title,
    string Subtitle,
    bool CanOpen);

public sealed record IslandToolboxSnapshot(
    bool AutoAccept,
    bool OriginalMedia,
    bool AirPlayEnabled,
    string SaveFolder,
    bool NeedsServiceInstall,
    bool NeedsServiceRepair,
    IslandClipboardItem? LatestClipboard,
    string IslandTheme = "Obsidian",
    bool DiscoveryEveryone = true,
    bool ChromecastEnabled = false,
    bool ChromecastRunning = false,
    string ChromecastCompanionUrl = "",
    IReadOnlyList<IslandCapabilityBadge>? Capabilities = null,
    bool ShowCapabilityBanner = false,
    bool ClockUse24Hour = false,
    bool ClipboardEnabled = true,
    bool ClipboardAutoCopy = true,
    bool ClipboardAutoOpenLinks = true,
    string ClipboardEndpointUrl = "",
    string ClipboardPortalUrl = "",
    IReadOnlyList<IslandClipboardEntry>? ClipboardEntries = null,
    string ClipboardQrUrl = "",
    string MirrorSwitchWarning = "",
    string NearbySwitchWarning = "",
    bool IsServiceRepairing = false,
    bool IslandAutoHide = true,
    bool AutoRepairOnNetworkSwitch = true,
    bool ClipboardPinEnabled = false,
    string ClipboardPin = "",
    int ClipboardAuthSessions = 0,
    bool StartOnWindowsStartup = false);

public sealed record IslandClipboardItem(
    string Source,
    string Kind,
    string Title,
    string Preview,
    string? Url,
    bool IsLink,
    bool IsOutgoing = false);

public sealed record IslandStatusSnapshot(
    string DeviceName,
    bool HardwareSupported,
    bool ServiceConnected,
    bool RadioOn,
    int Channel,
    bool AirPlayRunning,
    string AirPlayActiveDevice,
    bool SendActive,
    string SendTitle,
    string SendDetail,
    double SendProgress,
    bool SendWaiting,
    IReadOnlyList<IslandPeerItem> Peers,
    IslandOfferItem? ActiveOffer,
    bool QuickShareEnabled = true,
    bool QuickShareRunning = false,
    string ActiveNearbyService = "airdrop",
    IslandWifiSnapshot? Wifi = null,
    IslandToolboxSnapshot? Toolbox = null,
    string IslandTheme = "Obsidian",
    int ContactsOnlyCount = 0,
    bool BeaconUnavailable = false,
    bool ChromecastRunning = false,
    string ChromecastActiveDevice = "",
    IslandMediaInfo? ActiveMedia = null,
    bool IsActiveServiceEnabled = true,
    bool AirDropEnabled = true,
    bool HasInternet = true,
    bool ShowWifiInternetNotice = false)
{
    public bool IsQuickShareMode => string.Equals(ActiveNearbyService, "quickshare", StringComparison.OrdinalIgnoreCase);
}

public static class IslandFormat
{
    public static string FormatCompactPeersSummary(IReadOnlyList<IslandPeerItem> peers)
    {
        if (peers.Count == 0) return "";
        int android = peers.Count(p => p.IsQuickShare);
        int apple = peers.Count - android;
        if (apple > 0 && android > 0) return $"{apple} Apple · {android} Android";
        if (android > 0) return $"{android} Android {(android == 1 ? "device" : "devices")}";
        return $"{apple} Apple {(apple == 1 ? "device" : "devices")}";
    }
}

public sealed class IslandCallbacks
{
    public Action? OpenAirPlayWindow { get; init; }
    public Action? StopAirPlaySession { get; init; }
    public Action? ScanNearby { get; init; }
    public Action<string>? QuickSendToPeer { get; init; }
    public Action<string, string[]>? DropFilesOnPeer { get; init; }
    public Action<string[]>? DropFilesToIsland { get; init; }
    public Action<string>? AcceptOffer { get; init; }
    public Action<string>? DeclineOffer { get; init; }
    public Action<string>? OpenSavedFolder { get; init; }
    public Action<string>? DismissOffer { get; init; }
    public Action<string>? OpenUrl { get; init; }
    public Action<string>? SwitchNearbyService { get; init; }
    public Action? HideIslandRequested { get; init; }
    public Action? OnHubOpened { get; init; }
    public Action<string?>? WifiScan { get; init; }
    public Action<string, string?, bool?, bool>? WifiConnect { get; init; }
    public Action? WifiDisconnect { get; init; }
    public Action<string>? WifiForget { get; init; }
    public Action<string, bool>? WifiSetAuto { get; init; }
    public Action<string>? SetAirDropMode { get; init; }
    public Action<bool>? ToggleAutoAccept { get; init; }
    public Action<bool>? ToggleOriginalMedia { get; init; }
    public Action<bool>? ToggleAirPlayEnabled { get; init; }
    public Action? EnableOrRepairService { get; init; }
    public Action? QuitAppRequested { get; init; }
    public Action<string>? SelectIslandTheme { get; init; }
    public Action? CopyLatestClipboardToPc { get; init; }
    public Action<bool>? ToggleChromecastEnabled { get; init; }
    public Action? OpenCastWindow { get; init; }
    public Action? StopCastSession { get; init; }
    public Action? RunHardwareCheck { get; init; }
    public Action? DismissCapabilityBanner { get; init; }
    public Action<string>? SendMediaCommand { get; init; }
    public Action<int>? SetVolumePercent { get; init; }
    public Action<bool>? ToggleClockFormat { get; init; }
    public Action<string>? CopyClipboardEntry { get; init; }
    public Action<string>? OpenClipboardEntry { get; init; }
    public Action? ClearClipboardHistory { get; init; }
    public Action<bool>? ToggleClipboardEnabled { get; init; }
    public Action<bool, string>? UpdateClipboardPin { get; init; }
    public Action? RegenerateClipboardPin { get; init; }
    public Action? RevokeClipboardSessions { get; init; }
    public Action<bool>? ToggleClipboardAutoCopy { get; init; }
    public Action<bool>? ToggleClipboardAutoOpenLinks { get; init; }
    public Action<string>? CopyStringToPc { get; init; }
    public Action? BrowseSaveFolder { get; init; }
    public Action<bool>? ToggleActiveServicePower { get; init; }
    public Action? DismissSwitchWarning { get; init; }
    public Action<bool>? ToggleIslandAutoHide { get; init; }
    public Action<bool>? ToggleAutoRepairNetwork { get; init; }
    public Action<bool>? ToggleStartOnStartup { get; init; }
}
