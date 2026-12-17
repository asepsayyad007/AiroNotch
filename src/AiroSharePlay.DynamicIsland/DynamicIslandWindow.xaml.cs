// Portions of notch geometry, spring morph, cursor-yield, and glass-tile aesthetics adapted from
// Fuwni/dynamic-island-windows (MIT License, Copyright (c) 2026 mykolaichechelnytskyi)
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using AiroSharePlay.Core;
using Forms = System.Windows.Forms;

namespace AiroSharePlay.DynamicIsland;

public partial class DynamicIslandWindow : Window
{
    readonly bool _headless;
    readonly IslandCallbacks _callbacks;

    readonly Spring _widthSpring = new(136) { Stiffness = 490, Damping = 31 };
    readonly Spring _heightSpring = new(34) { Stiffness = 490, Damping = 31 };
    readonly Spring _scaleXSpring = new(1) { Stiffness = 430, Damping = 16 };
    readonly Spring _scaleYSpring = new(1) { Stiffness = 430, Damping = 16 };
    readonly Spring _leadX = new(0) { Stiffness = 260, Damping = 17 };
    readonly Spring _leadY = new(0) { Stiffness = 260, Damping = 17 };
    readonly Spring _bodyX = new(0) { Stiffness = 140, Damping = 20 };
    readonly Spring _bodyY = new(0) { Stiffness = 140, Damping = 20 };
    bool _compactHovered;
    Point _pullPoint;
    bool _pullPointSet;
    double _ripple;
    double _ripplePhase;
    bool _approachHot;

    readonly CursorYield _cursorYield = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();

    DispatcherTimer? _yieldTimer;
    DispatcherTimer? _hoverCollapseTimer;
    DispatcherTimer? _toastTimer;
    DispatcherTimer? _clipboardTimer;
    DispatcherTimer? _offerDoneTimer;
    DispatcherTimer? _nearbyScanTimer;
    DispatcherTimer? _serviceBannerTimer;
    bool _hasServiceSnapshot;
    bool _lastAirDropOn;
    bool _lastQuickShareOn;
    bool _lastAirPlayOn;
    bool _lastChromecastOn;
    CompactServiceNotice? _compactServiceNotice;
    sealed record CompactServiceNotice(
        string Label,
        BrandIconKind Kind,
        string ToneKey,
        bool IsTurnOn,
        string? GlyphChar = null,
        bool IsConnecting = false,
        bool ShowRetry = false,
        string? RetryDeviceName = null,
        bool IsBluetoothNotice = false,
        string ActionLabel = "Retry",
        string ActionKind = "retry");
    bool _nearbyScanning;
    bool _nearbyScanningAnim;
    bool _radarPulseFast;

    IntPtr _hwnd;
    bool _rendering;
    TimeSpan _lastRenderTime = TimeSpan.Zero;
    bool _userExpanded;
    bool _draggingOver;
    bool _fullscreenMuted;
    bool _syncingModeUi;
    bool _syncingTabUi;
    bool _syncingToolsUi;
    bool _editingInput;
    bool _wifiScanningAnim;
    bool _wifiConnectingAnim;
    bool _radarPulseAnim;
    bool _eqBarsAnim;
    bool _offerWaveAnim;
    bool _callRingAnim;
    bool _callWaveAnim;
    bool _compactMediaVisible;
    bool _compactBatteryVisible;
    bool _compactMissedVisible;
    bool _compactUnreadVisible;
    bool _compactRetryVisible;
    bool _compactConnectingAnim;
    bool _syncPrevRetrySpinning;
    bool _syncingBtAutoToggle;
    bool _compactShowingTime = true;
    bool _expandedShowingTime = true;
    const long CompactIdleFadeMs = 3 * 60 * 1000;
    const long CompactIdleAutoHideMs = 10 * 60 * 1000;
    const double CompactIdleOpacity = 0.50;

    bool _clockUse24Hour = false;
    bool _autoHideWhenIdle = true;
    bool _idleFaded;
    long _compactIdleSinceMs;
    bool _airDropNoticeDismissed;
    bool _wasAirDropInternetOff;
    bool _tucked;
    bool _retuckAfterBanner;
    DateTime _tuckCooldownUntilUtc = DateTime.MinValue;
    IntPtr _expandFgHwnd;
    string? _lastCompletedOfferId;
    string? _clipboardKey;
    string? _lastQrUrl;
    bool _clipQrOpen;
    int _dragStartScreenY;
    bool _dragTracking;
    bool _waitDragRelease;
    bool _suppressNextClick;
    bool _handleHovered;
    bool _handleDragTracking;
    int _handleDragStartScreenY;
    bool _suppressNextHandleClick;
    bool _wifiHiddenOpen;
    bool _hiddenPwdRevealed;
    bool _syncingHiddenPwd;
    string _activeThemeId = "Obsidian";

    IslandDisplayMode _mode = IslandDisplayMode.Compact;
    IslandHubTab _activeTab = IslandHubTab.Drop;
    IslandStatusSnapshot? _snapshot;
    IslandClipboardItem? _clipboardNotice;
    string _toastTitle = "";
    string _toastSub = "";
    string? _completedOfferDismissedId;
    string? _wifiNetworksKey;
    string? _wifiExpandedSsid;
    string? _wifiPasswordNeededSsid;
    string? _wifiPendingJoinSsid;
    string? _pluginsKey;
    string? _btDevicesKey;
    string? _btNearbyKey;
    string? _btApprovedKey;
    string? _btBlockedKey;
    string? _btContactsKey;
    string? _btRecentsKey;
    string? _btMessagesKey;
    string? _btNotifsKey;
    bool _syncContactsSpinning;
    bool _syncRecentsSpinning;
    bool _syncMessagesSpinning;
    bool _syncingMediaSrc;
    bool _syncingStrictProfile;
    bool _syncingWifiToggle;
    bool? _wifiSwitchPendingTarget;
    long _wifiSwitchPendingSinceMs;
    bool _btHealSpinning;
    bool? _btSwitchPendingTarget;
    long _btSwitchPendingSinceMs;
    string? _selectedBtDeviceId;
    bool _btShowNearby;
    bool _btManageProfileOpen;
    readonly HashSet<string> _dismissedBlockedKeys = new(StringComparer.OrdinalIgnoreCase);
    string? _btPairingKey;
    sealed record BtDetailItem(string Sender, string TargetRecipient, string Body, string Meta, bool IsMessage, bool IsOutgoing);
    BtDetailItem? _btActiveDetail;
    BtDetailItem? _pendingNotchBannerItem;
    DispatcherTimer? _expandedNotifTimer;
    bool _compactChargingAnim;
    bool _compactBatteryLoadingAnim;
    bool _expandedBatteryLoadingAnim;
    bool _btDashBatteryLoadingAnim;
    bool _otpNoticeActive;
    string _activeOtpCode = "";
    DispatcherTimer? _otpTimer;
    bool _incomingCallRinging;
    bool _incomingCallTuneEnabled = true;
    string? _lastIncomingCallKey;
    bool _callMinimizedToCompact;
    bool _compactCallAnim;
    DispatcherTimer? _callDurationTimer;
    readonly List<(string Id, Border SwatchBorder)> _themeSwatchBorders = [];

    public IslandDisplayMode CurrentMode => _mode;
    public bool IsCallMinimizedToCompact => _callMinimizedToCompact;
    public bool IsCompactCallBadgeVisible => CompactCallBadge?.Visibility == Visibility.Visible;
    public string CallStatusLabelForTest => CallStatusText?.Text ?? "";
    public string CompactCallTimerForTest => CompactCallTimerText?.Text ?? "";
    public void MinimizeCallToCompactForTest()
    {
        _callMinimizedToCompact = true;
        _userExpanded = false;
        ReconcileMode(pulseOnChange: true);
    }
    public void RestoreCallFromCompactForTest() => CompactCallBadge_Click(this, new RoutedEventArgs());
    public double CurrentNotchWidth => Island.Width;
    public double CurrentNotchHeight => Island.Height;
    public string CompactRightLabel => CompactRightText.Text;
    public string CompactTitleLabel => CompactTitleText.Text;
    public bool IsCompactTitleVisible => CompactTitleText.Visibility == Visibility.Visible;
    public BrandIconKind CompactPrimaryBrand => CompactBrandIcon.Kind;
    public bool IsWifiSystemSwitchOnForTest => WifiMasterSwitch?.IsChecked == true;
    public string WifiSsidTextForTest => WifiSsidLabel?.Text ?? "";
    public bool IsWifiScanEnabledForTest => WifiScanBtn?.IsEnabled == true;
    public bool IsCompactMediaButtonVisible => CompactMediaBtn.Visibility == Visibility.Visible;
    public bool IsCompactBannerGlyphVisible => CompactBannerGlyph.Visibility == Visibility.Visible;
    public bool IsCompactBatteryLoadingVisible => CompactPhoneBatteryBadge.Visibility == Visibility.Visible && CompactPhoneBatteryLoadingBar.Visibility == Visibility.Visible;
    public bool IsCompactBatteryTextVisible => CompactPhoneBatteryBadge.Visibility == Visibility.Visible && CompactPhoneBatteryText.Visibility == Visibility.Visible;
    public bool IsCompactRetryVisible => CompactRetryBtn.Visibility == Visibility.Visible;
    public bool IsAirDropNoticeVisible => AirDropInternetNoticeBanner.Visibility == Visibility.Visible;
    public bool IsInternetDotGreen => TryFindResource("NotchSuccess") is Brush ok && Equals(CompactRightDot.Fill, ok);
    public string ActiveThemeId => _activeThemeId;
    public Geometry? CurrentShapeGeometry => IslandShape.Data;
    public bool IsTucked => _tucked;
    public string? ActiveCompactBannerLabel => _compactServiceNotice?.Label;
    public bool IsIdleFaded => _idleFaded;
    public double CompactIslandOpacity => Island.Opacity;
    public string ActiveBtSubTab => BtSubRecentsBtn.IsChecked == true ? "Recents"
        : BtSubContactsBtn.IsChecked == true ? "Contacts"
        : BtSubMessagesBtn.IsChecked == true ? "Messages"
        : "Notifications";
    public bool IsIncomingCallTuneRequested => _incomingCallRinging;
    public bool IsIncomingCallTuneEnabled => _incomingCallTuneEnabled;
    public bool IsBtDashboardVisible => BtDashboardPanel.Visibility == Visibility.Visible;
    public int BtBlockedCardCount => BtBlockedPanel.Children.Count;
    public int BtApprovedProfileCount => BtApprovedPanel.Children.Count;
    public bool IsBtScanVisible => BtScanBtn.Visibility == Visibility.Visible;
    public bool IsBtMasterSwitchOnForTest => BtMasterSwitch?.IsChecked == true;
    public bool IsBtProfileSuiteVisibleForTest => BtProfileSuiteCard.Visibility == Visibility.Visible;
    public bool IsBtHealVisibleForTest => BtHealBtn?.Visibility == Visibility.Visible;
    public bool IsBtHealSpinningForTest => _btHealSpinning;
    public string FirstBtNearbyActionForTest => FindFirstButtonText(BtNearbyPanel);
    public string FirstBtApprovedConnectLabelForTest => FindFirstButtonText(BtApprovedPanel);
    static string FindFirstButtonText(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is Button b)
            {
                if (b.Content is string s) return s;
                if (b.Content is Panel p)
                {
                    foreach (UIElement child in p.Children)
                        if (child is TextBlock tb && !string.IsNullOrEmpty(tb.Text) && tb.Text[0] < '\uE000')
                            return tb.Text;
                }
            }
            var inner = FindFirstButtonText(c);
            if (!string.IsNullOrEmpty(inner)) return inner;
        }
        return "";
    }
    public bool IsWifiSwitchLoadingForTest => Equals(WifiMasterSwitch?.Tag, "Loading");
    public bool IsBtSwitchLoadingForTest => Equals(BtMasterSwitch?.Tag, "Loading");
    public bool IsBtOffPlaceholderVisible => BtOffPlaceholderCard.Visibility == Visibility.Visible;
    public bool IsBtRadioOffCardVisible => BtRadioOffCard.Visibility == Visibility.Visible;
    public string CompactActionLabel => CompactRetryLabel?.Text ?? "";
    public bool IsViewingBtRecents => _mode == IslandDisplayMode.Expanded &&
                                      _activeTab == IslandHubTab.Bluetooth &&
                                      BtSubRecentsBtn.IsChecked == true;
    public int CompactMissedCallCount => CompactMissedCallBadge.Visibility == Visibility.Visible ? (_snapshot?.Bluetooth?.UnreadMissedCalls ?? 0) : 0;
    public bool IsExpandedMissedBadgeVisible => ExpandedMissedCallBadge?.Visibility == Visibility.Visible;
    public string BtCallTuneTooltip => (BtCallTuneBtn?.ToolTip as string) ?? "";

    public DynamicIslandWindow(IslandCallbacks callbacks, bool headlessTest = false)
    {
        _callbacks = callbacks;
        _headless = headlessTest;
        InitializeComponent();
        _compactIdleSinceMs = _clock.ElapsedMilliseconds;

        WifiHiddenSsidBox.TextChanged += (_, _) =>
            WifiHiddenSsidHint.Visibility = string.IsNullOrEmpty(WifiHiddenSsidBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        BuildThemeSwatches();
        ApplyIslandTheme(_activeThemeId);
        UpdateLiveClock();
        var asmVer = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
        if (asmVer is not null && IslandAboutVersionText is not null)
            IslandAboutVersionText.Text = $"v{asmVer.Major}.{asmVer.Minor}.{asmVer.Build}";

        if (_headless)
        {
            ShowInTaskbar = false;
            Left = -32000;
            Top = -32000;
        }

        SourceInitialized += (_, _) => OnSourceInitialized();
        Loaded += (_, _) =>
        {
            UpdateGeometry();
            if (!_headless)
            {
                PositionTopCenter();
                TickCursorAndFullscreen();
            }
        };
        Closed += (_, _) => Cleanup();
    }

    void OnSourceInitialized()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        int ex = IslandNative.GetWindowLong(_hwnd, IslandNative.GWL_EXSTYLE);
        int extra = IslandNative.WS_EX_TOOLWINDOW | IslandNative.WS_EX_NOACTIVATE |
                    (_headless ? 0 : IslandNative.WS_EX_TRANSPARENT);
        IslandNative.SetWindowLong(_hwnd, IslandNative.GWL_EXSTYLE, ex | extra);

        if (_headless) return;

        PositionTopCenter();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _yieldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(14) };
        _yieldTimer.Tick += (_, _) => TickCursorAndFullscreen();
        _yieldTimer.Start();
    }

    void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(PositionTopCenter);

    public void PositionTopCenter()
    {
        if (_headless) return;
        try
        {
            var screen = Forms.Screen.PrimaryScreen;
            if (screen is null) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            double monLeftDip = screen.Bounds.Left / scaleX;
            double monWidthDip = screen.Bounds.Width / scaleX;
            double monTopDip = screen.Bounds.Top / scaleY;

            Left = Math.Round(monLeftDip + (monWidthDip - Width) / 2.0);
            Top = Math.Round(monTopDip);
            if (_hwnd != IntPtr.Zero) IslandNative.KeepTopmost(_hwnd);
        }
        catch { }
    }

    public void ApplyTheme(bool dark)
    {
        // When Windows theme changes and current theme is default Obsidian/FrostLight, adapt automatically;
        // custom named themes (Aurora, Ocean, Sunset, Midnight) keep their rich hue.
        if (_activeThemeId is "Obsidian" or "FrostLight")
            ApplyIslandTheme(dark ? "Obsidian" : "FrostLight");
    }

    public void ApplyIslandTheme(string? themeId)
    {
        var spec = IslandThemes.Get(themeId);
        _activeThemeId = spec.Id;
        IslandThemes.ApplyToResources(Resources, spec.Id);
        if (ActiveThemeNameText is not null)
            ActiveThemeNameText.Text = spec.Name;
        UpdateThemeSwatchSelection();
    }

    void BuildThemeSwatches()
    {
        _themeSwatchBorders.Clear();
        ThemeSwatchesPanel.Children.Clear();
        foreach (var theme in IslandThemes.All)
        {
            var ring = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(2),
                Margin = new Thickness(4, 0, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = theme.Name,
                Child = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = theme.SwatchBrush,
                },
            };
            ring.MouseLeftButtonUp += (_, _) =>
            {
                ApplyIslandTheme(theme.Id);
                PulseBounce(1.04);
                _callbacks.SelectIslandTheme?.Invoke(theme.Id);
            };
            _themeSwatchBorders.Add((theme.Id, ring));
            ThemeSwatchesPanel.Children.Add(ring);
        }
        UpdateThemeSwatchSelection();
    }

    void UpdateThemeSwatchSelection()
    {
        foreach (var (id, border) in _themeSwatchBorders)
        {
            bool selected = string.Equals(id, _activeThemeId, StringComparison.OrdinalIgnoreCase);
            if (selected)
                border.SetResourceReference(Border.BorderBrushProperty, "NotchText");
            else
                border.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");
        }
    }

    public void UpdateSnapshot(IslandStatusSnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.IslandTheme) &&
            !string.Equals(snapshot.IslandTheme, _activeThemeId, StringComparison.OrdinalIgnoreCase))
        {
            ApplyIslandTheme(snapshot.IslandTheme);
        }
        _snapshot = snapshot;
        bool isIncomingNow = snapshot.ActiveCall is { } ac &&
                             string.Equals(ac.State, "Incoming", StringComparison.OrdinalIgnoreCase);
        string? callKey = isIncomingNow && snapshot.ActiveCall is { } acKey
            ? $"{acKey.DeviceName}|{acKey.CallerName}|{acKey.PhoneNumber}"
            : null;
        bool freshIncomingCall = isIncomingNow && !string.Equals(callKey, _lastIncomingCallKey, StringComparison.Ordinal);
        _lastIncomingCallKey = callKey;

        if (_tucked && (snapshot.SendActive || snapshot.ActiveOffer is { IsPendingDecision: true } || snapshot.ActiveCall is not null))
            UntuckIsland(expandHub: false);
        else if (freshIncomingCall && _userExpanded)
            _userExpanded = false;

        ApplySnapshotToUi(snapshot);
        ReconcileMode(pulseOnChange: freshIncomingCall);
    }

    public void ShowDeviceFound(string peerName, string protocol = "airdrop")
    {
        if (string.IsNullOrWhiteSpace(peerName)) return;
        if (_tucked) UntuckIsland(expandHub: false);
        bool isQs = string.Equals(protocol, "quickshare", StringComparison.OrdinalIgnoreCase);
        _toastTitle = $"Found {peerName}";
        _toastSub = isQs
            ? "Android · Nearby Share · Drop or click Open"
            : "Apple · AirDrop · Drop or click Open";
        ToastTitleText.Text = _toastTitle;
        ToastSubText.Text = _toastSub;
        ToastBrandIcon.Kind = isQs ? BrandIconKind.QuickShare : BrandIconKind.AirDrop;
        ToastBrandIcon.SetResourceReference(BrandIcon.ForegroundProperty, isQs ? "NotchSuccess" : "NotchAccent");
        ToastIconBadge.SetResourceReference(Border.BackgroundProperty, isQs ? "NotchSuccessSubtle" : "NotchAccentSubtle");

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer?.Stop();
            _toastTimer = null;
            ReconcileMode(pulseOnChange: false);
        };
        _toastTimer.Start();

        AnimateNotificationPanel(PanelToast);
        ReconcileMode(pulseOnChange: true);
    }

    public void ShowClipboardNotice(IslandClipboardItem item)
    {
        if (_tucked) UntuckIsland(expandHub: false);
        _clipboardNotice = item;
        string toneKey = item.IsOutgoing ? "NotchSuccess" : "NotchAccent";
        string subtleKey = item.IsOutgoing ? "NotchSuccessSubtle" : "NotchAccentSubtle";
        ClipNoticeIconBadge.SetResourceReference(Border.BackgroundProperty, subtleKey);
        ClipNoticeGlyph.SetResourceReference(TextBlock.ForegroundProperty, toneKey);
        ClipNoticeGlyph.Text = item.IsOutgoing ? "\uE898" : "\uE896";
        ClipNoticeTitle.Text = item.IsOutgoing
            ? $"Sent to Mobile · {item.Kind}"
            : $"{item.Source} → PC · {item.Kind}";
        ClipNoticePreview.Text = item.Preview;
        ClipOpenLinkBtn.Visibility = item.IsLink && !string.IsNullOrWhiteSpace(item.Url)
            ? Visibility.Visible
            : Visibility.Collapsed;

        _clipboardTimer?.Stop();
        _clipboardTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.2) };
        _clipboardTimer.Tick += (_, _) =>
        {
            _clipboardTimer?.Stop();
            _clipboardTimer = null;
            _clipboardNotice = null;
            ReconcileMode(pulseOnChange: false);
        };
        _clipboardTimer.Start();

        AnimateNotificationPanel(PanelClipboard);
        ReconcileMode(pulseOnChange: true);
    }

    public void ShowOtpPopup(string code, string sender, string appName)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        if (_tucked) UntuckIsland(expandHub: false);

        var src = string.IsNullOrWhiteSpace(sender)
            ? (string.IsNullOrWhiteSpace(appName) ? "SMS" : appName)
            : (string.IsNullOrWhiteSpace(appName) || string.Equals(sender, appName, StringComparison.OrdinalIgnoreCase)
                ? sender.Trim()
                : $"{sender.Trim()} · {appName}");
        if (src.Length > 30) src = src[..29] + "…";

        _activeOtpCode = code.Trim();
        _otpNoticeActive = true;

        OtpSourceText.Text = $"OTP Code · {src}";
        OtpCodeText.Text = _activeOtpCode;
        OtpCopyBtn.Content = "Copy";

        if (ExpandedBtNotifBanner is not null)
        {
            ExpandedBtNotifCopyOtpBtn.Content = $"Copy {_activeOtpCode}";
            ExpandedBtNotifCopyOtpBtn.Visibility = Visibility.Visible;
            var otpDetail = new BtDetailItem(
                Sender: src,
                TargetRecipient: sender,
                Body: $"Verification Code / OTP: {_activeOtpCode}",
                Meta: $"{(string.IsNullOrWhiteSpace(appName) ? "OTP" : appName)} · {DateTime.Now:t}",
                IsMessage: true,
                IsOutgoing: false);
            _pendingNotchBannerItem = otpDetail;
            ShowExpandedBluetoothNotifBanner(otpDetail, TimeSpan.FromSeconds(10.0), keepOtpButton: true);
        }

        _otpTimer?.Stop();
        _otpTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10.0) };
        _otpTimer.Tick += (_, _) => DismissOtpPopup();
        _otpTimer.Start();

        if (!_headless && OtpCountdownFill is not null)
        {
            OtpCountdownFill.BeginAnimation(WidthProperty, null);
            OtpCountdownFill.Width = 336;
            OtpCountdownFill.BeginAnimation(WidthProperty, new DoubleAnimation(336, 0, TimeSpan.FromSeconds(10.0)));
        }

        AnimateNotificationPanel(PanelOtp);
        ReconcileMode(pulseOnChange: true);
    }

    void DismissOtpPopup()
    {
        _otpTimer?.Stop();
        _otpTimer = null;
        if (!_otpNoticeActive) return;
        _otpNoticeActive = false;
        _activeOtpCode = "";
        if (ExpandedBtNotifCopyOtpBtn is not null)
            ExpandedBtNotifCopyOtpBtn.Visibility = Visibility.Collapsed;
        ReconcileMode(pulseOnChange: false);
    }

    public void ShowBluetoothOutgoingMessageNotice(string recipient, string previewOrStatus, bool isCompleted, bool ok)
    {
        if (_tucked) UntuckIsland(expandHub: false);
        var who = string.IsNullOrWhiteSpace(recipient) ? "Contact" : recipient.Trim();
        var text = isCompleted
            ? (ok ? $"Sent to {who}" : $"SMS failed · {who}")
            : $"Sending to {who}…";
        if (text.Length > 36) text = text[..35] + "…";
        var tone = !isCompleted ? "NotchAccent" : (ok ? "NotchSuccess" : "NotchWarning");
        var notice = new CompactServiceNotice(
            text,
            BrandIconKind.AirDrop,
            tone,
            true,
            GlyphChar: isCompleted ? "\uE8BD" : "\uE724");
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(isCompleted ? 3.8 : 2.5));
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileMode(pulseOnChange: isCompleted);
    }

    public void ShowBluetoothNotification(string appName, string title, string message, bool isMessage)
    {
        if (_tucked) UntuckIsland(expandHub: false);
        var head = string.IsNullOrWhiteSpace(title) ? appName : title.Trim();
        var fullBody = string.IsNullOrWhiteSpace(message) ? head : message.Trim();
        var detail = new BtDetailItem(
            Sender: head,
            TargetRecipient: head,
            Body: fullBody,
            Meta: $"{(string.IsNullOrWhiteSpace(appName) ? "Phone" : appName)} · {DateTime.Now:t}",
            IsMessage: isMessage,
            IsOutgoing: false);
        _pendingNotchBannerItem = detail;

        var summary = string.IsNullOrWhiteSpace(message) ? head : $"{head}: {message}";
        if (summary.Length > 36) summary = summary[..35] + "…";
        var notice = new CompactServiceNotice(
            summary,
            BrandIconKind.AirDrop,
            isMessage ? "NotchSuccess" : "NotchAccent",
            true,
            GlyphChar: isMessage ? "\uE8BD" : "\uEA8F");
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(5.5));
        ShowExpandedBluetoothNotifBanner(detail, TimeSpan.FromSeconds(6.0), keepOtpButton: false);
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileMode(pulseOnChange: true);
    }

    void ShowExpandedBluetoothNotifBanner(BtDetailItem detail, TimeSpan duration, bool keepOtpButton = false)
    {
        if (ExpandedBtNotifBanner is null) return;
        if (!keepOtpButton && ExpandedBtNotifCopyOtpBtn is not null)
            ExpandedBtNotifCopyOtpBtn.Visibility = Visibility.Collapsed;
        ExpandedBtNotifTitleText.Text = $"{detail.Sender} · {detail.Meta}";
        ExpandedBtNotifBodyText.Text = detail.Body;
        var fgKey = detail.IsMessage ? "NotchSuccess" : "NotchAccent";
        var bgKey = detail.IsMessage ? "NotchSuccessSubtle" : "NotchAccentSubtle";
        ExpandedBtNotifBanner.SetResourceReference(Border.BorderBrushProperty, fgKey);
        ExpandedBtNotifBadge.SetResourceReference(Border.BackgroundProperty, bgKey);
        ExpandedBtNotifGlyph.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        ExpandedBtNotifGlyph.Text = detail.IsMessage ? "\uE8BD" : "\uEA8F";
        ExpandedBtNotifBanner.Visibility = Visibility.Visible;

        _expandedNotifTimer?.Stop();
        _expandedNotifTimer = new DispatcherTimer { Interval = duration };
        _expandedNotifTimer.Tick += (_, _) => DismissExpandedBluetoothNotifBanner();
        _expandedNotifTimer.Start();
    }

    void DismissExpandedBluetoothNotifBanner()
    {
        _expandedNotifTimer?.Stop();
        _expandedNotifTimer = null;
        if (ExpandedBtNotifBanner is not null)
            ExpandedBtNotifBanner.Visibility = Visibility.Collapsed;
        if (_mode == IslandDisplayMode.Expanded)
            ReconcileExpandedImmediate();
    }

    void OpenBluetoothDetail(BtDetailItem detail, bool expandToBtTab = false)
    {
        _btActiveDetail = detail;
        BtDetailSenderText.Text = detail.IsOutgoing ? $"To {detail.TargetRecipient}" : detail.Sender;
        BtDetailMetaText.Text = detail.Meta;
        BtDetailBodyText.Text = detail.Body;
        var fgKey = detail.IsMessage ? "NotchSuccess" : "NotchAccent";
        var bgKey = detail.IsMessage ? "NotchSuccessSubtle" : "NotchAccentSubtle";
        BtMessageDetailCard.SetResourceReference(Border.BorderBrushProperty, fgKey);
        BtDetailBadge.SetResourceReference(Border.BackgroundProperty, bgKey);
        BtDetailGlyph.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        BtDetailGlyph.Text = detail.IsMessage ? "\uE8BD" : "\uEA8F";

        var resolvedPhone = ResolveContactOrNumber(detail.TargetRecipient);
        BtDetailCallBtn.Visibility = !string.IsNullOrEmpty(resolvedPhone) ? Visibility.Visible : Visibility.Collapsed;
        BtDetailReplyBtn.Visibility = detail.IsOutgoing ? Visibility.Collapsed : Visibility.Visible;
        BtMessageDetailCard.Visibility = Visibility.Visible;

        if (expandToBtTab)
        {
            ExpandHub(IslandHubTab.Bluetooth);
            if (detail.IsMessage) BtSubMessagesBtn.IsChecked = true;
            else BtSubNotifsBtn.IsChecked = true;
        }
        ReconcileExpandedImmediate();
    }

    string ResolveContactOrNumber(string nameOrPhone)
    {
        if (string.IsNullOrWhiteSpace(nameOrPhone)) return "";
        var contactMatch = (_snapshot?.Bluetooth?.Contacts ?? [])
            .FirstOrDefault(c => string.Equals(c.Name.Trim(), nameOrPhone.Trim(), StringComparison.OrdinalIgnoreCase));
        if (contactMatch is not null) return contactMatch.Phone;
        var digits = new string(nameOrPhone.Where(c => char.IsDigit(c) || c == '+').ToArray());
        return digits.Length >= 3 ? digits : "";
    }

    public void ShowBluetoothConnecting(string deviceName)
    {
        if (_tucked) UntuckIsland(expandHub: false);
        var cleanName = string.IsNullOrWhiteSpace(deviceName) ? "Device" : deviceName.Trim();
        var shownName = cleanName;
        var prefix = "Connecting · ";
        int maxNameLen = Math.Max(8, 34 - prefix.Length);
        if (shownName.Length > maxNameLen)
            shownName = shownName[..(maxNameLen - 1)] + "…";
        var notice = new CompactServiceNotice(
            $"{prefix}{shownName}…",
            BrandIconKind.AirDrop,
            "NotchAccent",
            true,
            GlyphChar: "\uE702",
            IsConnecting: true,
            ShowRetry: false,
            RetryDeviceName: cleanName,
            IsBluetoothNotice: true);
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(30));
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileMode(pulseOnChange: false);
    }

    public void ShowBluetoothConnectionNotice(string deviceName, bool connected, bool allowRetry = true)
    {
        if (_tucked) UntuckIsland(expandHub: false);
        var cleanName = string.IsNullOrWhiteSpace(deviceName) ? "Device" : deviceName.Trim();
        var shownName = cleanName;
        var suffix = connected ? " · Connected" : " · Disconnected";
        int maxNameLen = Math.Max(8, 36 - suffix.Length);
        if (shownName.Length > maxNameLen)
            shownName = shownName[..(maxNameLen - 1)] + "…";
        var notice = new CompactServiceNotice(
            shownName + suffix,
            BrandIconKind.AirDrop,
            connected ? "NotchSuccess" : "NotchDanger",
            true,
            GlyphChar: "\uE702",
            IsConnecting: false,
            ShowRetry: !connected && allowRetry,
            RetryDeviceName: cleanName,
            IsBluetoothNotice: true);
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(connected ? 3.5 : (allowRetry ? 9.0 : 4.2)));
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileMode(pulseOnChange: false);
    }

    public void ShowBluetoothRetryNotice(string deviceName, string statusLabel = "Offline")
    {
        if (_tucked) UntuckIsland(expandHub: false);
        var cleanName = string.IsNullOrWhiteSpace(deviceName) ? "Device" : deviceName.Trim();
        var shownName = cleanName;
        var suffix = $" · {statusLabel}";
        int maxNameLen = Math.Max(8, 36 - suffix.Length);
        if (shownName.Length > maxNameLen)
            shownName = shownName[..(maxNameLen - 1)] + "…";
        var notice = new CompactServiceNotice(
            shownName + suffix,
            BrandIconKind.AirDrop,
            "NotchDanger",
            true,
            GlyphChar: "\uE702",
            IsConnecting: false,
            ShowRetry: true,
            RetryDeviceName: cleanName,
            IsBluetoothNotice: true);
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(12.0));
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileMode(pulseOnChange: false);
    }

    public void ShowBluetoothSystemOffNotice()
    {
        if (_tucked) UntuckIsland(expandHub: false);
        var notice = new CompactServiceNotice(
            "Bluetooth : OFF",
            BrandIconKind.AirDrop,
            "NotchDanger",
            true,
            GlyphChar: "\uE702",
            IsConnecting: false,
            ShowRetry: true,
            RetryDeviceName: "Bluetooth",
            IsBluetoothNotice: true,
            ActionLabel: "Turn On",
            ActionKind: "turnon_bt");
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(18.0));
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileMode(pulseOnChange: false);
    }

    public void ShowBluetoothRadioOnNotice()
    {
        if (_tucked) UntuckIsland(expandHub: false);
        var notice = new CompactServiceNotice(
            "Bluetooth · On",
            BrandIconKind.AirDrop,
            "NotchSuccess",
            true,
            GlyphChar: "\uE702",
            IsConnecting: false,
            ShowRetry: false,
            IsBluetoothNotice: true);
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(3.0));
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileMode(pulseOnChange: false);
    }

    void SetCompactConnectingAnimation(bool active)
    {
        if (_headless) return;
        if (active && !_compactConnectingAnim)
        {
            _compactConnectingAnim = true;
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            CompactBannerGlyphScale?.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.88, 1.24, TimeSpan.FromMilliseconds(620)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            CompactBannerGlyphScale?.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.88, 1.24, TimeSpan.FromMilliseconds(620)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            CompactStatusBarScale?.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.78, 1.38, TimeSpan.FromMilliseconds(620)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            CompactStatusBarScale?.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.78, 1.38, TimeSpan.FromMilliseconds(620)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            CompactStatusBar?.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.42, 1.0, TimeSpan.FromMilliseconds(620)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        }
        else if (!active && _compactConnectingAnim)
        {
            _compactConnectingAnim = false;
            CompactBannerGlyphScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CompactBannerGlyphScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CompactStatusBarScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CompactStatusBarScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CompactStatusBar?.BeginAnimation(OpacityProperty, null);
            if (CompactStatusBar is not null) CompactStatusBar.Opacity = 1.0;
        }
    }

    public void ShowMobileChargingEffect(string deviceName, int percent, int chargeDelta, bool justStarted)
    {
        if (_tucked)
        {
            // Keep a user-hidden island tucked during battery percentage ticks while charging;
            // only peek briefly if charging just started, then auto-tuck back.
            if (!justStarted)
            {
                if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
                return;
            }
            UntuckIsland(expandHub: false);
            _retuckAfterBanner = true;
        }
        var cleanName = string.IsNullOrWhiteSpace(deviceName) ? "Phone" : deviceName.Trim();
        if (justStarted)
        {
            var suffix = " · Charging";
            int maxLen = Math.Max(8, 34 - suffix.Length);
            if (cleanName.Length > maxLen) cleanName = cleanName[..(maxLen - 1)] + "…";
            var notice = new CompactServiceNotice(
                cleanName + suffix,
                BrandIconKind.AirDrop,
                "NotchSuccess",
                true,
                GlyphChar: "\uE945");
            ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(4.5));
        }

        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        AnimateChargingPulse(justStarted);
        ReconcileMode(pulseOnChange: justStarted);
    }

    public void ShowBattery80Alert(string deviceName, int percent)
    {
        var cleanName = string.IsNullOrWhiteSpace(deviceName) ? "Phone" : deviceName.Trim();
        if (_tucked)
        {
            UntuckIsland(expandHub: false);
            _retuckAfterBanner = true;
        }
        var suffix = $" · {Math.Clamp(percent, 0, 100)}% Charged";
        int maxLen = Math.Max(8, 34 - suffix.Length);
        if (cleanName.Length > maxLen) cleanName = cleanName[..(maxLen - 1)] + "…";
        var notice = new CompactServiceNotice(
            cleanName + suffix,
            BrandIconKind.AirDrop,
            "NotchSuccess",
            true,
            GlyphChar: "\uE945");
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(6.5));
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        AnimateChargingPulse(true);
        ReconcileMode(pulseOnChange: true);
    }

    void AnimateChargingPulse(bool major)
    {
        if (_headless) return;
        PulseBounce(major ? 1.068 : 1.032);
        Kick(major ? 2.6 : 1.1);
        if (IslandShine is not null)
        {
            IslandShine.BeginAnimation(OpacityProperty, new DoubleAnimation(0, major ? 0.65 : 0.35, TimeSpan.FromMilliseconds(260))
            {
                AutoReverse = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            });
        }
        if (CompactPhoneBatteryScale is not null)
        {
            var pop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
            var from = major ? 0.78 : 0.88;
            CompactPhoneBatteryScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(from, 1.0, TimeSpan.FromMilliseconds(340)) { EasingFunction = pop });
            CompactPhoneBatteryScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(from, 1.0, TimeSpan.FromMilliseconds(340)) { EasingFunction = pop });
        }
    }

    void SetBatteryLoadBarAnimation(TranslateTransform? slide, double trackWidth, double thumbWidth, bool active, ref bool stateFlag)
    {
        if (slide is null) return;
        if (_headless)
        {
            stateFlag = false;
            return;
        }
        if (active && !stateFlag)
        {
            stateFlag = true;
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(-thumbWidth, trackWidth, TimeSpan.FromMilliseconds(850))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = ease,
                });
        }
        else if (!active && stateFlag)
        {
            stateFlag = false;
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.X = -thumbWidth;
        }
    }

    void SetCompactChargingAnimation(bool active)
    {
        if (_headless) return;
        if (active && !_compactChargingAnim)
        {
            _compactChargingAnim = true;
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            CompactBatteryGlyphScale?.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.90, 1.28, TimeSpan.FromMilliseconds(680)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            CompactBatteryGlyphScale?.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.90, 1.28, TimeSpan.FromMilliseconds(680)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            CompactPhoneBatteryBadge?.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.76, 1.0, TimeSpan.FromMilliseconds(850)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        }
        else if (!active && _compactChargingAnim)
        {
            _compactChargingAnim = false;
            CompactBatteryGlyphScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CompactBatteryGlyphScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CompactPhoneBatteryScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CompactPhoneBatteryScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CompactPhoneBatteryBadge?.BeginAnimation(OpacityProperty, null);
            if (CompactBatteryGlyphScale is not null) { CompactBatteryGlyphScale.ScaleX = 1.0; CompactBatteryGlyphScale.ScaleY = 1.0; }
            if (CompactPhoneBatteryScale is not null) { CompactPhoneBatteryScale.ScaleX = 1.0; CompactPhoneBatteryScale.ScaleY = 1.0; }
            if (CompactPhoneBatteryBadge is not null) CompactPhoneBatteryBadge.Opacity = 1.0;
        }
    }

    public void ShowCompactClipboardNotice(string label, bool isOutgoing = false)
    {
        if (_tucked) UntuckIsland(expandHub: false);
        var notice = new CompactServiceNotice(
            label,
            BrandIconKind.AirDrop,
            isOutgoing ? "NotchSuccess" : "NotchAccent",
            true,
            GlyphChar: isOutgoing ? "\uE898" : "\uE77F");
        ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(2.4));
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileMode(pulseOnChange: false);
    }

    public void ExpandHub(IslandHubTab? tab = null)
    {
        if (tab is { } targetTab)
            SelectHubTab(targetTab);
        if (_tucked)
        {
            UntuckIsland(expandHub: true);
            return;
        }
        bool wasExpanded = _userExpanded;
        _userExpanded = true;
        if (!wasExpanded && !_headless)
            _expandFgHwnd = IslandNative.GetForegroundWindow();
        ReconcileMode(pulseOnChange: true);
        if (wasExpanded && _activeTab == IslandHubTab.Bluetooth && BtSubRecentsBtn?.IsChecked == true)
            TriggerAcknowledgeMissedCalls();
        else if (!wasExpanded)
            _callbacks.OnHubOpened?.Invoke();
        if ((tab is IslandHubTab.Bluetooth || (tab is null && _activeTab == IslandHubTab.Bluetooth)) &&
            BtSubRecentsBtn?.IsChecked == true)
            TriggerAcknowledgeMissedCalls();
    }

    void TriggerAcknowledgeMissedCalls()
    {
        if (_snapshot?.Bluetooth is { UnreadMissedCalls: > 0 } bt)
            _snapshot = _snapshot with { Bluetooth = bt with { UnreadMissedCalls = 0 } };
        if (CompactMissedCallBadge is not null) CompactMissedCallBadge.Visibility = Visibility.Collapsed;
        if (ExpandedMissedCallBadge is not null) ExpandedMissedCallBadge.Visibility = Visibility.Collapsed;
        _callbacks.AcknowledgeMissedCalls?.Invoke();
    }

    public void CollapseHub()
    {
        _userExpanded = false;
        _expandFgHwnd = IntPtr.Zero;
        _btShowNearby = false;
        ExitInputFocus();
        _callbacks.StopBluetoothDiscovery?.Invoke();
        ReconcileMode(pulseOnChange: false);
    }

    public void SelectHubTab(IslandHubTab tab)
    {
        _activeTab = tab;
        if (TabBodyDrop is null || HubTabWifi is null || HubTabClipboard is null ||
            HubTabMedia is null || HubTabMirror is null || HubTabTools is null)
            return;
        _syncingTabUi = true;
        try
        {
            HubTabDrop.IsChecked = tab == IslandHubTab.Drop;
            HubTabWifi.IsChecked = tab == IslandHubTab.Wifi;
            HubTabBluetooth.IsChecked = tab == IslandHubTab.Bluetooth;
            HubTabClipboard.IsChecked = tab == IslandHubTab.Clipboard;
            HubTabMirror.IsChecked = tab == IslandHubTab.Mirror;
            HubTabMedia.IsChecked = tab == IslandHubTab.Media;
            HubTabTools.IsChecked = tab is IslandHubTab.Tools or IslandHubTab.About;
        }
        finally
        {
            _syncingTabUi = false;
        }
        TabBodyDrop.Visibility = tab == IslandHubTab.Drop ? Visibility.Visible : Visibility.Collapsed;
        TabBodyWifi.Visibility = tab == IslandHubTab.Wifi ? Visibility.Visible : Visibility.Collapsed;
        TabBodyBluetooth.Visibility = tab == IslandHubTab.Bluetooth ? Visibility.Visible : Visibility.Collapsed;
        TabBodyClipboard.Visibility = tab == IslandHubTab.Clipboard ? Visibility.Visible : Visibility.Collapsed;
        TabBodyMirror.Visibility = tab == IslandHubTab.Mirror ? Visibility.Visible : Visibility.Collapsed;
        TabBodyMedia.Visibility = tab == IslandHubTab.Media ? Visibility.Visible : Visibility.Collapsed;
        TabBodyTools.Visibility = tab == IslandHubTab.Tools ? Visibility.Visible : Visibility.Collapsed;
        TabBodyAbout.Visibility = tab == IslandHubTab.About ? Visibility.Visible : Visibility.Collapsed;
        if (tab != IslandHubTab.Wifi)
            ExitInputFocus();
        if (tab == IslandHubTab.Bluetooth)
        {
            if (BtSubRecentsBtn is not null)
                BtSubRecentsBtn.IsChecked = true;
            TriggerAcknowledgeMissedCalls();
            bool btOn = _snapshot?.Bluetooth?.BluetoothEnabled != false && _snapshot?.Bluetooth?.SystemRadioOn != false;
            bool anyConnected = _snapshot?.Bluetooth?.Devices?.Any(d => d.Connected) == true;
            bool hasApprovedProfiles = (_snapshot?.Bluetooth?.ApprovedProfiles?.Count ?? 0) > 0;
            if (btOn && ((!anyConnected && !hasApprovedProfiles) || _btShowNearby))
                _callbacks.ScanBluetooth?.Invoke();
        }
        else
        {
            _callbacks.StopBluetoothDiscovery?.Invoke();
        }

        AnimateTabEntrance();
        if (_mode == IslandDisplayMode.Expanded || _userExpanded)
            ReconcileExpandedImmediate();
    }

    void ReconcileExpandedImmediate()
    {
        if (_mode == IslandDisplayMode.Expanded)
            ReconcileMode(pulseOnChange: false);
        if (!_headless)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_mode == IslandDisplayMode.Expanded)
                    ReconcileMode(pulseOnChange: false);
            }, DispatcherPriority.Loaded);
        }
    }

    void AnimateTabEntrance()
    {
        if (_headless || TabContentHost is null || TabSlide is null) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TabSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        TabContentHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
    }

    public void NotifyWifiReply(string ssid, string error)
    {
        if (string.IsNullOrWhiteSpace(error)) return;
        _wifiPendingJoinSsid = null;
        if (string.Equals(error, "password needed", StringComparison.OrdinalIgnoreCase))
        {
            _wifiPasswordNeededSsid = ssid;
            _wifiExpandedSsid = ssid;
            _wifiNetworksKey = null;
            if (_snapshot?.Wifi is not null)
                ApplyWifiSnapshot(_snapshot.Wifi);
            ExpandHub(IslandHubTab.Wifi);
        }
        else
        {
            WifiAlertText.Text = error;
            WifiAlertBox.Visibility = Visibility.Visible;
            ReconcileExpandedImmediate();
        }
    }

    public void SetModeForTest(IslandDisplayMode mode)
    {
        _mode = mode;
        ApplyModeVisuals(mode);
        var (w, h) = MeasureTargetSize(mode);
        _widthSpring.Snap(w);
        _heightSpring.Snap(h);
        Island.Width = w;
        Island.Height = h;
        ShadowHost.Width = w;
        ShadowHost.Height = h;
        UpdateGeometry();
    }

    void ApplySnapshotToUi(IslandStatusSnapshot s)
    {
        bool radioStarting = IsAirDropStarting(s);
        bool qsStarting = s.IsQuickShareMode && s.IsActiveServiceEnabled && !s.QuickShareRunning;
        _syncingModeUi = true;
        try
        {
            IslandAppleBtn.IsChecked = !s.IsQuickShareMode;
            IslandAndroidBtn.IsChecked = s.IsQuickShareMode;
            HubTabDrop.Tag = s.IsQuickShareMode ? "brand:quickshare" : "brand:airdrop";
            HubTabMirror.Tag = (s.ChromecastRunning || (s.IsQuickShareMode && !(s.AirPlayRunning || (s.Toolbox?.AirPlayEnabled ?? false))))
                ? "brand:chromecast" : "brand:airplay";
            string modeTone = !s.IsActiveServiceEnabled ? "NotchTextMuted" : (s.IsQuickShareMode ? "NotchSuccess" : "NotchAccent");
            string modeSubtle = !s.IsActiveServiceEnabled ? "NotchChipBg" : (s.IsQuickShareMode ? "NotchSuccessSubtle" : "NotchAccentSubtle");
            RadarBrandIcon.Kind = s.IsQuickShareMode ? BrandIconKind.QuickShare : BrandIconKind.AirDrop;
            RadarBrandIcon.SetResourceReference(BrandIcon.ForegroundProperty, modeTone);
            RadarCenterBadge.SetResourceReference(Border.BackgroundProperty, modeSubtle);
            RadarRing1.SetResourceReference(Shape.StrokeProperty, modeTone);
            DropTargetBrandIcon.Kind = s.IsQuickShareMode ? BrandIconKind.QuickShare : BrandIconKind.AirDrop;
            DropTargetBrandIcon.SetResourceReference(BrandIcon.ForegroundProperty, s.IsQuickShareMode ? "NotchSuccess" : "NotchAccent");
            NearbyPowerToggle.IsChecked = s.IsActiveServiceEnabled;
            if (NearbySwitchLabel is not null)
            {
                NearbySwitchLabel.Text = !s.IsActiveServiceEnabled
                    ? "Off"
                    : (radioStarting || qsStarting) ? "Starting…" : "On";
                string swTone = !s.IsActiveServiceEnabled
                    ? "NotchTextMuted"
                    : (s.IsQuickShareMode ? "NotchSuccess" : "NotchAccent");
                NearbySwitchLabel.SetResourceReference(TextBlock.ForegroundProperty, swTone);
            }
            if (!s.IsActiveServiceEnabled && _nearbyScanning)
            {
                _nearbyScanTimer?.Stop();
                SetNearbyScanAnimation(false);
            }
            bool busyScanOrStart = _nearbyScanning || radioStarting || qsStarting;
            ScanNearbyBtn.IsEnabled = s.IsActiveServiceEnabled && !busyScanOrStart;
            ScanNearbyBtn.Opacity = !s.IsActiveServiceEnabled ? 0.42 : (busyScanOrStart ? 0.86 : 1.0);
            if (DropScanLabel is not null)
                DropScanLabel.Text = (radioStarting || qsStarting) ? "Starting…" : (_nearbyScanning ? "Scanning" : "Scan");
            AnimateSpinIcon(DropScanRotate, busyScanOrStart, ref _nearbyScanningAnim, 680);
        }
        finally
        {
            _syncingModeUi = false;
        }

        DetectServiceTransition(s);

        // Compact notch pill:
        // - During transient ON/OFF notifications, starting, transfers, or alerts: shows status dot + SVG + label
        // - Settled relaxed state: shows crisp colored SVG logo(s) (+ optional peer count) and tightly auto-fits width with no blank gap
        _clockUse24Hour = s.Toolbox?.ClockUse24Hour ?? _clockUse24Hour;
        _autoHideWhenIdle = s.Toolbox?.IslandAutoHide ?? _autoHideWhenIdle;
        _incomingCallTuneEnabled = s.Toolbox?.IncomingCallTuneEnabled ?? _incomingCallTuneEnabled;
        UpdateCallTuneButtons();
        string compactStatusKey;
        bool androidRunning = s.QuickShareEnabled || s.ChromecastRunning;
        bool appleRunning = s.AirDropEnabled || s.AirPlayRunning;
        bool anySharingOrMirrorRunning = androidRunning || appleRunning;
        bool airdropRadioHoldingCard = !s.IsQuickShareMode && s.AirDropEnabled && (s.RadioOn || radioStarting);
        bool internetOn = s.HasInternet;
        string internetDotKey = internetOn ? "NotchSuccess" : "NotchDanger";
        bool wifiInternetDown = airdropRadioHoldingCard && s.ShowWifiInternetNotice && !internetOn;
        bool isLiveAndroid = androidRunning && !appleRunning;
        string nowTime = FormatClockNow();

        bool showClock = true;
        bool showStatusDot = false;
        bool showTitle = false;
        int compactPeerBadge = 0;
        string? bannerGlyph = null;
        var primaryKind = s.IsQuickShareMode ? BrandIconKind.QuickShare : BrandIconKind.AirDrop;
        BrandIconKind? secondaryKind = null;
        string rightLabel = nowTime;

        bool mediaPlaying = s.ActiveMedia is { IsPlaying: true };
        bool showMediaIcon = mediaPlaying && !s.SendActive &&
                             string.IsNullOrWhiteSpace(s.ChromecastActiveDevice) &&
                             string.IsNullOrWhiteSpace(s.AirPlayActiveDevice) &&
                             _compactServiceNotice is null;

        if (!string.IsNullOrWhiteSpace(s.ChromecastActiveDevice))
        {
            primaryKind = BrandIconKind.Chromecast;
            showTitle = true;
            CompactTitleText.Text = $"Cast · {s.ChromecastActiveDevice}";
            rightLabel = "Live";
            showClock = false;
            compactStatusKey = "NotchSuccess";
        }
        else if (!string.IsNullOrWhiteSpace(s.AirPlayActiveDevice))
        {
            primaryKind = BrandIconKind.AirPlay;
            showTitle = true;
            CompactTitleText.Text = $"AirPlay · {s.AirPlayActiveDevice}";
            rightLabel = "Live";
            showClock = false;
            compactStatusKey = "NotchAccent";
        }
        else if (s.SendActive)
        {
            primaryKind = s.IsQuickShareMode ? BrandIconKind.QuickShare : BrandIconKind.AirDrop;
            showTitle = true;
            CompactTitleText.Text = s.SendTitle;
            rightLabel = s.SendWaiting ? "Waiting" : $"{s.SendProgress:0}%";
            showClock = false;
            compactStatusKey = isLiveAndroid ? "NotchSuccess" : "NotchAccent";
        }
        else if (_compactServiceNotice is { } svcNotice)
        {
            primaryKind = svcNotice.Kind;
            bannerGlyph = svcNotice.GlyphChar;
            showStatusDot = true;
            showTitle = true;
            CompactTitleText.Text = svcNotice.Label;
            compactStatusKey = svcNotice.ToneKey;
        }
        else if (IsAirDropStarting(s) || qsStarting)
        {
            primaryKind = qsStarting ? BrandIconKind.QuickShare : BrandIconKind.AirDrop;
            showStatusDot = true;
            showTitle = true;
            CompactTitleText.Text = qsStarting ? "Nearby Share : Starting…" : "AirDrop : Starting…";
            compactStatusKey = qsStarting ? "NotchSuccess" : "NotchAccent";
        }
        else if (s.AirDropEnabled && !s.IsQuickShareMode && s.ContactsOnlyCount > 0 && s.Peers.Count == 0)
        {
            primaryKind = BrandIconKind.AirDrop;
            showStatusDot = true;
            showTitle = true;
            CompactTitleText.Text = "Contacts Only";
            compactStatusKey = "NotchWarning";
        }
        else if (s.AirDropEnabled && !s.IsQuickShareMode && !s.HardwareSupported && !s.AirPlayRunning)
        {
            primaryKind = BrandIconKind.AirDrop;
            showStatusDot = true;
            showTitle = true;
            CompactTitleText.Text = "AirDrop Unavailable";
            compactStatusKey = "NotchWarning";
        }
        else if (!s.IsQuickShareMode && s.AirDropEnabled && string.Equals(s.Wifi?.Radio, "error", StringComparison.OrdinalIgnoreCase))
        {
            primaryKind = BrandIconKind.AirDrop;
            showStatusDot = true;
            showTitle = true;
            CompactTitleText.Text = "AirDrop Paused";
            compactStatusKey = "NotchWarning";
        }
        else if (!anySharingOrMirrorRunning)
        {
            primaryKind = s.IsQuickShareMode ? BrandIconKind.QuickShare : BrandIconKind.AirDrop;
            compactStatusKey = "NotchTextMuted";
        }
        else if (isLiveAndroid)
        {
            if (s.QuickShareEnabled)
            {
                primaryKind = BrandIconKind.QuickShare;
                if (s.ChromecastRunning) secondaryKind = BrandIconKind.Chromecast;
            }
            else
            {
                primaryKind = BrandIconKind.Chromecast;
            }
            compactPeerBadge = s.Peers.Count;
            compactStatusKey = (s.QuickShareRunning || s.ChromecastRunning) ? "NotchSuccess" : "NotchWarning";
        }
        else
        {
            if (s.AirDropEnabled && !s.IsQuickShareMode)
            {
                primaryKind = BrandIconKind.AirDrop;
                if (s.AirPlayRunning) secondaryKind = BrandIconKind.AirPlay;
                compactPeerBadge = s.Peers.Count;
            }
            else
            {
                primaryKind = BrandIconKind.AirPlay;
            }
            compactStatusKey = "NotchAccent";
        }

        if (_compactServiceNotice is null && s.ActiveCall is not null)
        {
            showTitle = false;
            showStatusDot = false;
        }

        _compactShowingTime = showClock;
        _expandedShowingTime = true;
        CompactRightText.Text = rightLabel;
        CompactRightText.SetResourceReference(TextBlock.ForegroundProperty, showClock ? "NotchText" : compactStatusKey);
        CompactRightDot.Visibility = Visibility.Visible;
        CompactRightDot.SetResourceReference(Shape.FillProperty, internetDotKey);

        if (ExpandedClockText is not null)
        {
            ExpandedClockText.Text = nowTime;
            ExpandedClockText.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextSub");
        }
        CompactStatusBar.Visibility = showStatusDot ? Visibility.Visible : Visibility.Collapsed;
        CompactStatusBar.SetResourceReference(Shape.FillProperty, compactStatusKey);
        bool useGlyph = !string.IsNullOrEmpty(bannerGlyph);
        CompactBrandIcon.Visibility = useGlyph ? Visibility.Collapsed : Visibility.Visible;
        CompactBrandIcon.Kind = primaryKind;
        CompactBrandIcon.SetResourceReference(BrandIcon.ForegroundProperty, compactStatusKey);
        CompactBannerGlyph.Visibility = useGlyph ? Visibility.Visible : Visibility.Collapsed;
        if (useGlyph)
        {
            CompactBannerGlyph.Text = bannerGlyph;
            CompactBannerGlyph.SetResourceReference(TextBlock.ForegroundProperty, compactStatusKey);
        }
        CompactSecondaryBrandIcon.Visibility = secondaryKind is not null && !showTitle ? Visibility.Visible : Visibility.Collapsed;
        if (secondaryKind is { } secKind)
        {
            CompactSecondaryBrandIcon.Kind = secKind;
            CompactSecondaryBrandIcon.SetResourceReference(BrandIcon.ForegroundProperty, compactStatusKey);
        }
        CompactPeerBadge.Visibility = compactPeerBadge > 0 && !showTitle ? Visibility.Visible : Visibility.Collapsed;
        if (compactPeerBadge > 0)
        {
            CompactPeerBadge.Text = $"· {compactPeerBadge}";
            CompactPeerBadge.SetResourceReference(TextBlock.ForegroundProperty, compactStatusKey);
        }
        CompactTitleText.Visibility = showTitle ? Visibility.Visible : Visibility.Collapsed;
        CompactTitleText.SetResourceReference(TextBlock.ForegroundProperty, showTitle && _compactServiceNotice is { IsTurnOn: true } ? compactStatusKey : "NotchText");
        ExpandedStatusBar.SetResourceReference(Shape.FillProperty, internetDotKey);

        bool mediaStateChanged = showMediaIcon != _compactMediaVisible;
        _compactMediaVisible = showMediaIcon;
        CompactMediaBtn.Visibility = showMediaIcon ? Visibility.Visible : Visibility.Collapsed;

        var btPhoneWithBat =
            s.Bluetooth?.Devices?.FirstOrDefault(d => d.Connected && d.Kind == "Phone" && (d.BatteryPercent is int || d.IsBatteryPending)) ??
            s.Bluetooth?.Devices?.FirstOrDefault(d => d.Connected && (d.BatteryPercent is int || d.IsBatteryPending));
        bool showChargingBannerAndBadge = _compactServiceNotice is { GlyphChar: "\uE945" };
        if ((!showTitle || showChargingBannerAndBadge) && btPhoneWithBat?.BatteryPercent is int phoneBat)
        {
            bool charging = btPhoneWithBat.IsCharging;
            var (fgKey, bgKey) = charging ? ("NotchSuccess", "NotchSuccessSubtle") : GetBatteryColorKeys(phoneBat);
            CompactPhoneBatteryBadge.Visibility = Visibility.Visible;
            CompactPhoneBatteryBadge.SetResourceReference(Border.BackgroundProperty, bgKey);
            if (charging)
                CompactPhoneBatteryBadge.SetResourceReference(Border.BorderBrushProperty, "NotchSuccess");
            else
                CompactPhoneBatteryBadge.BorderBrush = Brushes.Transparent;
            CompactPhoneBatteryIPhoneIcon.Visibility = charging ? Visibility.Collapsed : Visibility.Visible;
            CompactPhoneBatteryGlyph.Visibility = charging ? Visibility.Visible : Visibility.Collapsed;
            CompactPhoneBatteryGlyph.Text = "\uE945";
            CompactPhoneBatteryText.Text = $"{phoneBat}%";
            CompactPhoneBatteryText.Visibility = Visibility.Visible;
            CompactPhoneBatteryLoadingBar.Visibility = Visibility.Collapsed;
            SetBatteryLoadBarAnimation(CompactBatteryLoadSlide, 24, 11, false, ref _compactBatteryLoadingAnim);
            CompactPhoneBatteryText.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            CompactPhoneBatteryGlyph.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            CompactPhoneBatteryIPhoneIcon.SetResourceReference(BrandIcon.ForegroundProperty, fgKey);
            CompactPhoneBatteryBadge.ToolTip = charging
                ? (btPhoneWithBat.ChargeDelta > 0
                    ? $"Charging · {phoneBat}% (+{btPhoneWithBat.ChargeDelta}% this session)"
                    : $"Charging · {phoneBat}%")
                : $"Battery · {phoneBat}%";
            SetCompactChargingAnimation(charging);

            if (ExpandedPhoneBatteryBadge is not null && ExpandedPhoneBatteryBox is not null &&
                ExpandedPhoneBatteryGlyph is not null && ExpandedPhoneBatteryText is not null)
            {
                ExpandedPhoneBatteryBadge.Visibility = Visibility.Visible;
                ExpandedPhoneBatteryBox.SetResourceReference(Border.BackgroundProperty, bgKey);
                if (charging)
                    ExpandedPhoneBatteryBox.SetResourceReference(Border.BorderBrushProperty, "NotchSuccess");
                else
                    ExpandedPhoneBatteryBox.BorderBrush = Brushes.Transparent;
                if (ExpandedPhoneBatteryIPhoneIcon is not null)
                {
                    ExpandedPhoneBatteryIPhoneIcon.Visibility = charging ? Visibility.Collapsed : Visibility.Visible;
                    ExpandedPhoneBatteryIPhoneIcon.SetResourceReference(BrandIcon.ForegroundProperty, fgKey);
                }
                ExpandedPhoneBatteryGlyph.Visibility = charging ? Visibility.Visible : Visibility.Collapsed;
                ExpandedPhoneBatteryGlyph.Text = "\uE945";
                ExpandedPhoneBatteryText.Text = $"{phoneBat}%";
                ExpandedPhoneBatteryText.Visibility = Visibility.Visible;
                ExpandedPhoneBatteryLoadingBar.Visibility = Visibility.Collapsed;
                SetBatteryLoadBarAnimation(ExpandedBatteryLoadSlide, 22, 10, false, ref _expandedBatteryLoadingAnim);
                ExpandedPhoneBatteryGlyph.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
                ExpandedPhoneBatteryText.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
                ExpandedPhoneBatteryBadge.ToolTip = $"{btPhoneWithBat.Name} · {phoneBat}%";
            }
        }
        else if ((!showTitle || showChargingBannerAndBadge) && btPhoneWithBat is { IsBatteryPending: true })
        {
            SetCompactChargingAnimation(false);
            CompactPhoneBatteryBadge.Visibility = Visibility.Visible;
            CompactPhoneBatteryBadge.SetResourceReference(Border.BackgroundProperty, "NotchAccentSubtle");
            CompactPhoneBatteryBadge.BorderBrush = Brushes.Transparent;
            CompactPhoneBatteryGlyph.Visibility = Visibility.Collapsed;
            CompactPhoneBatteryIPhoneIcon.Visibility = Visibility.Visible;
            CompactPhoneBatteryIPhoneIcon.SetResourceReference(BrandIcon.ForegroundProperty, "NotchAccent");
            CompactPhoneBatteryText.Visibility = Visibility.Collapsed;
            CompactPhoneBatteryLoadingBar.Visibility = Visibility.Visible;
            CompactPhoneBatteryBadge.ToolTip = $"Reading live battery from {btPhoneWithBat.Name}…";
            SetBatteryLoadBarAnimation(CompactBatteryLoadSlide, 24, 11, true, ref _compactBatteryLoadingAnim);

            if (ExpandedPhoneBatteryBadge is not null && ExpandedPhoneBatteryBox is not null &&
                ExpandedPhoneBatteryGlyph is not null && ExpandedPhoneBatteryText is not null)
            {
                ExpandedPhoneBatteryBadge.Visibility = Visibility.Visible;
                ExpandedPhoneBatteryBox.SetResourceReference(Border.BackgroundProperty, "NotchAccentSubtle");
                ExpandedPhoneBatteryBox.BorderBrush = Brushes.Transparent;
                if (ExpandedPhoneBatteryIPhoneIcon is not null)
                {
                    ExpandedPhoneBatteryIPhoneIcon.Visibility = Visibility.Visible;
                    ExpandedPhoneBatteryIPhoneIcon.SetResourceReference(BrandIcon.ForegroundProperty, "NotchAccent");
                }
                ExpandedPhoneBatteryGlyph.Visibility = Visibility.Collapsed;
                ExpandedPhoneBatteryText.Visibility = Visibility.Collapsed;
                ExpandedPhoneBatteryLoadingBar.Visibility = Visibility.Visible;
                ExpandedPhoneBatteryBadge.ToolTip = $"Reading live battery from {btPhoneWithBat.Name}…";
                SetBatteryLoadBarAnimation(ExpandedBatteryLoadSlide, 22, 10, true, ref _expandedBatteryLoadingAnim);
            }
        }
        else
        {
            CompactPhoneBatteryBadge.Visibility = Visibility.Collapsed;
            CompactPhoneBatteryLoadingBar.Visibility = Visibility.Collapsed;
            CompactPhoneBatteryText.Visibility = Visibility.Visible;
            SetBatteryLoadBarAnimation(CompactBatteryLoadSlide, 24, 11, false, ref _compactBatteryLoadingAnim);
            SetCompactChargingAnimation(false);
            if (ExpandedPhoneBatteryBadge is not null)
            {
                ExpandedPhoneBatteryBadge.Visibility = Visibility.Collapsed;
                ExpandedPhoneBatteryLoadingBar.Visibility = Visibility.Collapsed;
                ExpandedPhoneBatteryText.Visibility = Visibility.Visible;
                SetBatteryLoadBarAnimation(ExpandedBatteryLoadSlide, 22, 10, false, ref _expandedBatteryLoadingAnim);
            }
        }

        bool showCompactCall = !showTitle && s.ActiveCall is not null;
        if (CompactCallBadge is not null)
        {
            CompactCallBadge.Visibility = showCompactCall ? Visibility.Visible : Visibility.Collapsed;
            if (showCompactCall && s.ActiveCall is { } cc)
            {
                bool isActiveCall = string.Equals(cc.State, "Active", StringComparison.OrdinalIgnoreCase);
                bool isIncomingCall = string.Equals(cc.State, "Incoming", StringComparison.OrdinalIgnoreCase);
                string compactDur = isActiveCall
                    ? (cc.StartedAtUtc is not null ? BluetoothCallService.FormatCallDuration(cc.StartedAtUtc) : cc.DurationText)
                    : (isIncomingCall ? "Ring" : "Call");
                CompactCallTimerText.Text = compactDur;
                CompactCallBadge.ToolTip = $"{cc.CallerName} ({compactDur}) — click to open Call card";
            }
            SetCompactCallAnimation(showCompactCall);
        }

        int unreadMissed = IsViewingBtRecents ? 0 : (s.Bluetooth?.UnreadMissedCalls ?? 0);
        int unreadMsgs = s.Bluetooth?.UnreadMessages ?? 0;

        bool showCompactAlerts = !showTitle;
        CompactMissedCallBadge.Visibility = showCompactAlerts && unreadMissed > 0 ? Visibility.Visible : Visibility.Collapsed;
        CompactMissedCallCountText.Text = unreadMissed > 9 ? "9+" : unreadMissed.ToString();
        CompactMissedCallCountText.Visibility = unreadMissed > 1 ? Visibility.Visible : Visibility.Collapsed;

        CompactUnreadMsgBadge.Visibility = showCompactAlerts && unreadMsgs > 0 ? Visibility.Visible : Visibility.Collapsed;
        CompactUnreadMsgCountText.Text = unreadMsgs > 9 ? "9+" : unreadMsgs.ToString();
        CompactUnreadMsgCountText.Visibility = unreadMsgs > 1 ? Visibility.Visible : Visibility.Collapsed;

        if (_compactServiceNotice is { ActionKind: "turnon_bt" } &&
            (s.Bluetooth?.SystemRadioOn == true || s.Bluetooth?.BluetoothEnabled == false))
        {
            _compactServiceNotice = null;
            _serviceBannerTimer?.Stop();
        }

        bool showRetryBtn = _compactServiceNotice is { ShowRetry: true };
        CompactRetryBtn.Visibility = showRetryBtn ? Visibility.Visible : Visibility.Collapsed;
        CompactRetryBtn.Tag = _compactServiceNotice?.ActionKind == "turnon_bt"
            ? "turnon_bt"
            : (_compactServiceNotice?.RetryDeviceName ?? "");
        if (CompactRetryLabel is not null)
            CompactRetryLabel.Text = _compactServiceNotice?.ActionLabel ?? "Retry";
        if (CompactRetryGlyph is not null)
            CompactRetryGlyph.Text = _compactServiceNotice?.ActionKind == "turnon_bt" ? "\uE7E8" : "\uE72C";
        CompactRetryBtn.ToolTip = _compactServiceNotice?.ActionKind == "turnon_bt"
            ? "Turn on Windows Bluetooth"
            : "Retry Bluetooth connection";
        SetCompactConnectingAnimation(_compactServiceNotice is { IsConnecting: true });

        if (ExpandedMissedCallBadge is not null && ExpandedMissedCallText is not null)
        {
            ExpandedMissedCallBadge.Visibility = unreadMissed > 0 ? Visibility.Visible : Visibility.Collapsed;
            ExpandedMissedCallText.Text = unreadMissed > 9 ? "9+" : unreadMissed.ToString();
        }
        if (ExpandedUnreadMsgBadge is not null && ExpandedUnreadMsgText is not null)
        {
            ExpandedUnreadMsgBadge.Visibility = unreadMsgs > 0 ? Visibility.Visible : Visibility.Collapsed;
            ExpandedUnreadMsgText.Text = unreadMsgs > 9 ? "9+" : unreadMsgs.ToString();
        }

        bool batteryVisChanged = (CompactPhoneBatteryBadge.Visibility == Visibility.Visible) != _compactBatteryVisible;
        bool missedVisChanged = (CompactMissedCallBadge.Visibility == Visibility.Visible) != _compactMissedVisible;
        bool unreadVisChanged = (CompactUnreadMsgBadge.Visibility == Visibility.Visible) != _compactUnreadVisible;
        bool retryVisChanged = (CompactRetryBtn.Visibility == Visibility.Visible) != _compactRetryVisible;
        _compactBatteryVisible = CompactPhoneBatteryBadge.Visibility == Visibility.Visible;
        _compactMissedVisible = CompactMissedCallBadge.Visibility == Visibility.Visible;
        _compactUnreadVisible = CompactUnreadMsgBadge.Visibility == Visibility.Visible;
        _compactRetryVisible = CompactRetryBtn.Visibility == Visibility.Visible;

        CompactIdleLeft.Visibility = Visibility.Visible;
        CompactRightText.Visibility = Visibility.Visible;
        SetEqBarsAnimation(showMediaIcon);
        if ((mediaStateChanged || batteryVisChanged || missedVisChanged || unreadVisChanged || retryVisChanged || _compactServiceNotice is not null) &&
            _mode == IslandDisplayMode.Compact)
        {
            var (tw, th) = MeasureTargetSize(IslandDisplayMode.Compact);
            _widthSpring.Target = tw;
            _heightSpring.Target = th;
            EnsureRendering();
            if (mediaStateChanged || batteryVisChanged || missedVisChanged || unreadVisChanged || retryVisChanged)
                PulseBounce(1.028);
        }

        if (MediaTabTitle is not null && MediaTabSubtitle is not null && MediaTabPlayGlyph is not null)
        {
            var m = s.ActiveMedia;
            bool showPhoneBar = m is not null && (m.CanStreamAudioToPc || string.Equals(m.SourceKind, "Phone", StringComparison.OrdinalIgnoreCase));
            if (MediaPhoneBar is not null)
            {
                var prevBar = MediaPhoneBar.Visibility;
                MediaPhoneBar.Visibility = showPhoneBar ? Visibility.Visible : Visibility.Collapsed;
                if (prevBar != MediaPhoneBar.Visibility && _mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Media)
                    ReconcileExpandedImmediate();
            }
            if (MediaSrcAutoBtn is not null && MediaSrcPcBtn is not null && MediaSrcPhoneBtn is not null && m is not null)
            {
                _syncingMediaSrc = true;
                try
                {
                    var sel = (m.SelectedSource ?? "auto").ToLowerInvariant();
                    MediaSrcAutoBtn.IsChecked = sel == "auto";
                    MediaSrcPcBtn.IsChecked = sel == "pc";
                    MediaSrcPhoneBtn.IsChecked = sel == "phone";
                }
                finally { _syncingMediaSrc = false; }
            }
            if (MediaPhoneAudioBtn is not null && m is not null)
            {
                MediaPhoneAudioBtn.Visibility = m.CanStreamAudioToPc ? Visibility.Visible : Visibility.Collapsed;
                MediaPhoneAudioBtn.Content = m.IsStreamingAudioToPc ? "Streaming on PC" : "Phone Audio";
                MediaPhoneAudioBtn.Style = (Style)FindResource(m.IsStreamingAudioToPc ? "SuccessPill" : "PillBtn");
            }
            if (MediaTabArtGlyph is not null)
            {
                bool isPhone = m is not null && string.Equals(m.SourceKind, "Phone", StringComparison.OrdinalIgnoreCase);
                if (MediaTabPhoneIcon is not null)
                {
                    MediaTabPhoneIcon.Visibility = isPhone ? Visibility.Visible : Visibility.Collapsed;
                    MediaTabArtGlyph.Visibility = isPhone ? Visibility.Collapsed : Visibility.Visible;
                }
                else
                {
                    MediaTabArtGlyph.Text = isPhone ? "\uE8EA" : "\uE8D6";
                }
            }

            if (m is not null && (!string.IsNullOrWhiteSpace(m.Title) || m.IsPlaying))
            {
                bool hasTitle = !string.IsNullOrWhiteSpace(m.Title);
                MediaTabTitle.Text = hasTitle
                    ? m.Title
                    : (!string.IsNullOrWhiteSpace(m.AppName)
                        ? m.AppName
                        : (string.IsNullOrWhiteSpace(m.DeviceName) ? "Phone Media" : m.DeviceName));
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(m.Artist)) parts.Add(m.Artist);
                if (hasTitle && !string.IsNullOrWhiteSpace(m.AppName)) parts.Add(m.AppName);
                if (!string.IsNullOrWhiteSpace(m.DeviceName)) parts.Add(hasTitle ? m.DeviceName : $"{(m.IsPlaying ? "Playing" : "Paused")} on {m.DeviceName}");
                MediaTabSubtitle.Text = parts.Count > 0
                    ? string.Join(" · ", parts)
                    : (m.IsPlaying ? "Playing now" : "Paused on phone");
                var playGlyph = m.IsPlaying ? "\uE769" : "\uE768";
                MediaTabPlayGlyph.Text = playGlyph;
                if (MediaBottomPlayBtn is not null) MediaBottomPlayBtn.Tag = playGlyph;
            }
            else
            {
                MediaTabTitle.Text = "Nothing playing";
                MediaTabSubtitle.Text = m is { CanStreamAudioToPc: true }
                    ? "Play on phone or tap Phone Audio for PC speakers"
                    : "Play music or video on PC or connected phone";
                MediaTabPlayGlyph.Text = "\uE768";
                if (MediaBottomPlayBtn is not null) MediaBottomPlayBtn.Tag = "\uE768";
            }
        }

        ExpandedAirPlayText.Text = !string.IsNullOrWhiteSpace(s.AirPlayActiveDevice)
            ? $"Mirroring · {s.AirPlayActiveDevice}"
            : s.AirPlayRunning ? "Apple · AirPlay Receiver" : "Apple · AirPlay Paused";
        ExpandedStopAirPlayBtn.Visibility = !string.IsNullOrWhiteSpace(s.AirPlayActiveDevice)
            ? Visibility.Visible : Visibility.Collapsed;

        // Nearby alert banner (Dynamic switch notice / Service Update / Contacts Only / On-Demand — single banner)
        var prevDropBanner = DropAlertBanner.Visibility;
        string? nearbyWarn = s.Toolbox?.NearbySwitchWarning;
        DropAlertActionBtn.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(nearbyWarn))
        {
            DropAlertTitle.Text = s.IsQuickShareMode ? "Switched to Android" : "Switched to Apple";
            DropAlertDetail.Text = nearbyWarn;
            DropAlertDismissBtn.Visibility = Visibility.Visible;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else if (!s.IsQuickShareMode && s.Toolbox?.IsServiceRepairing == true)
        {
            DropAlertTitle.Text = "Updating AirDrop Service…";
            DropAlertDetail.Text = "Approve the Windows admin prompt and wait while the background service starts.";
            DropAlertActionBtn.Content = "Working…";
            DropAlertActionBtn.IsEnabled = false;
            DropAlertActionBtn.Visibility = Visibility.Visible;
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else if (!s.IsQuickShareMode && (s.Toolbox?.NeedsServiceInstall == true || s.Toolbox?.NeedsServiceRepair == true))
        {
            DropAlertTitle.Text = s.Toolbox.NeedsServiceInstall
                ? "AirDrop Service Not Enabled"
                : "AirDrop Service Update Needed";
            DropAlertDetail.Text = s.Toolbox.NeedsServiceInstall
                ? "Click Enable to install the background AirDrop service & firewall rules."
                : "Running app is newer than the installed background service. Click Repair to update & keep Wi-Fi synced.";
            DropAlertActionBtn.Content = s.Toolbox.NeedsServiceInstall ? "Enable" : "Repair";
            DropAlertActionBtn.IsEnabled = true;
            DropAlertActionBtn.Visibility = Visibility.Visible;
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else if (!s.IsQuickShareMode && !s.HardwareSupported)
        {
            var adBadge = s.Toolbox?.Capabilities?.FirstOrDefault(c => c.Id == "airdrop");
            DropAlertTitle.Text = "AirDrop Not Supported on This Wi-Fi Card";
            DropAlertDetail.Text = adBadge?.Detail ?? "AirPlay and Android Nearby Share remain available.";
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else if (!s.IsActiveServiceEnabled && !s.IsQuickShareMode && (s.QuickShareEnabled || s.ChromecastRunning))
        {
            DropAlertTitle.Text = "Android Services Are Active";
            DropAlertDetail.Text = "Toggle AirDrop ON above to switch (will turn off Android Nearby Share & Chromecast).";
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else if (!s.IsActiveServiceEnabled && s.IsQuickShareMode && (s.AirDropEnabled || s.AirPlayRunning))
        {
            DropAlertTitle.Text = "Apple Services Are Active";
            DropAlertDetail.Text = "Toggle Quick Share ON above to switch (will turn off Apple AirDrop & AirPlay).";
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else if (s.AirDropEnabled && s.ContactsOnlyCount > 0 && s.Peers.Count == 0)
        {
            DropAlertTitle.Text = s.ContactsOnlyCount == 1
                ? "Nearby Apple device is set to Contacts Only"
                : $"{s.ContactsOnlyCount} nearby Apple devices set to Contacts Only";
            DropAlertDetail.Text = "On your iPhone or iPad, set AirDrop to Everyone for 10 Minutes.";
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else if (!s.IsQuickShareMode && s.BeaconUnavailable && s.RadioOn && s.Peers.Count == 0)
        {
            DropAlertTitle.Text = "Bluetooth Beacon Off";
            DropAlertDetail.Text = "Turn on Windows Bluetooth for faster AirDrop discovery.";
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else if (!s.IsQuickShareMode && string.Equals(s.Wifi?.Radio, "error", StringComparison.OrdinalIgnoreCase))
        {
            DropAlertTitle.Text = "AirDrop Radio Paused";
            DropAlertDetail.Text = string.IsNullOrWhiteSpace(s.Wifi?.WifiError)
                ? "Toggle AirDrop off & on or click Scan to retry."
                : s.Wifi.WifiError;
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Visible;
        }
        else
        {
            DropAlertDismissBtn.Visibility = Visibility.Collapsed;
            DropAlertBanner.Visibility = Visibility.Collapsed;
        }
        var prevNoticeBanner = AirDropInternetNoticeBanner.Visibility;
        if (wifiInternetDown && !_wasAirDropInternetOff)
            _airDropNoticeDismissed = false;
        _wasAirDropInternetOff = wifiInternetDown;
        if (!s.IsQuickShareMode && s.HardwareSupported && s.ShowWifiInternetNotice && !_airDropNoticeDismissed)
        {
            AirDropInternetNoticeBanner.Visibility = Visibility.Visible;
            if (wifiInternetDown)
            {
                AirDropInternetNoticeBanner.SetResourceReference(Border.BackgroundProperty, "NotchDangerSubtle");
                AirDropInternetNoticeBanner.SetResourceReference(Border.BorderBrushProperty, "NotchDanger");
                AirDropInternetNoticeGlyph.Text = "\uE7BA";
                AirDropInternetNoticeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "NotchDanger");
                AirDropInternetNoticeTitle.Text = "AirDrop Active · Internet : Off";
                AirDropInternetNoticeDetail.Text = "While using AirDrop on Wi-Fi, internet is paused. Turn AirDrop off to restore Wi-Fi (or use Ethernet).";
            }
            else
            {
                AirDropInternetNoticeBanner.SetResourceReference(Border.BackgroundProperty, "NotchChipBg");
                AirDropInternetNoticeBanner.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");
                AirDropInternetNoticeGlyph.Text = "\uE946";
                AirDropInternetNoticeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "NotchAccent");
                AirDropInternetNoticeTitle.Text = "Notice · Dedicated Wi-Fi AirDrop Mode";
                AirDropInternetNoticeDetail.Text = "While using AirDrop on Wi-Fi, internet will pause until AirDrop is turned off.";
            }
        }
        else
        {
            AirDropInternetNoticeBanner.Visibility = Visibility.Collapsed;
        }
        if ((prevDropBanner != DropAlertBanner.Visibility || prevNoticeBanner != AirDropInternetNoticeBanner.Visibility) &&
            _mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Drop)
            ReconcileExpandedImmediate();

        ExpandedPeersList.ItemsSource = s.Peers;
        UpdateExpandedNoPeersHint();
        bool noPeers = s.Peers.Count == 0;
        ExpandedNoPeersText.Visibility = noPeers ? Visibility.Visible : Visibility.Collapsed;
        SetRadarPulseAnimation(noPeers && _userExpanded && _activeTab == IslandHubTab.Drop);
        ExpandedPeerCountText.Text = $"Nearby Devices ({s.Peers.Count})";

        ApplyWifiSnapshot(s.Wifi);
        ApplyToolboxSnapshot(s);

        // Sending panel
        SendingTitleText.Text = s.SendTitle;
        SendingDetailText.Text = s.SendDetail;
        SendingProgressBar.IsIndeterminate = s.SendWaiting;
        SendingProgressBar.Value = s.SendProgress;
        bool showPct = s.SendActive && !s.SendWaiting && s.SendProgress >= 1.0;
        SendingPctText.Text = $"{s.SendProgress:0}%";
        SendingPctText.Visibility = showPct ? Visibility.Visible : Visibility.Collapsed;

        // Incoming offer panel (iPhone AirDrop ripple waves + radial circular progress ring)
        if (s.ActiveOffer is { } offer)
        {
            if (offer.Id != _completedOfferDismissedId)
            {
                string toneKey = offer.IsQuickShare || offer.IsCompleted ? "NotchSuccess" : "NotchAccent";
                string subtleKey = offer.IsQuickShare || offer.IsCompleted ? "NotchSuccessSubtle" : "NotchAccentSubtle";
                OfferRipple1.SetResourceReference(Shape.StrokeProperty, toneKey);
                OfferRipple2.SetResourceReference(Shape.StrokeProperty, toneKey);
                OfferIconBadge.SetResourceReference(Border.BackgroundProperty, subtleKey);
                OfferBrandIcon.Kind = offer.IsQuickShare ? BrandIconKind.QuickShare : BrandIconKind.AirDrop;
                OfferBrandIcon.SetResourceReference(BrandIcon.ForegroundProperty, toneKey);
                OfferBrandIcon.Visibility = offer.IsCompleted ? Visibility.Collapsed : Visibility.Visible;
                OfferIconGlyph.SetResourceReference(TextBlock.ForegroundProperty, toneKey);
                OfferIconGlyph.Visibility = offer.IsCompleted ? Visibility.Visible : Visibility.Collapsed;
                OfferRingArc.SetResourceReference(Shape.StrokeProperty, toneKey);

                OfferSenderText.Text = $"{(offer.IsQuickShare ? "Quick Share" : "AirDrop")} · From {offer.Sender}";
                OfferSummaryText.Text = offer.Summary;
                OfferStatusText.Text = offer.Status;
                OfferProgressBar.Value = offer.Progress;
                OfferProgressBar.Visibility = offer.IsActive ? Visibility.Visible : Visibility.Collapsed;
                OfferAcceptBtn.Visibility = offer.IsPendingDecision ? Visibility.Visible : Visibility.Collapsed;
                OfferDeclineBtn.Visibility = offer.IsPendingDecision ? Visibility.Visible : Visibility.Collapsed;
                OfferOpenFolderBtn.Visibility = offer.IsCompleted && !string.IsNullOrWhiteSpace(offer.SavedFolder)
                    ? Visibility.Visible : Visibility.Collapsed;
                OfferDismissBtn.Visibility = offer.IsCompleted ? Visibility.Visible : Visibility.Collapsed;

                bool showRing = offer.IsActive || offer.IsCompleted;
                OfferRingHost.Visibility = showRing ? Visibility.Visible : Visibility.Collapsed;
                OfferRingPctText.Visibility = offer.IsActive ? Visibility.Visible : Visibility.Collapsed;
                OfferRingDoneGlyph.Visibility = offer.IsCompleted ? Visibility.Visible : Visibility.Collapsed;
                if (showRing)
                {
                    double pct = offer.IsCompleted ? 100.0 : Math.Clamp(offer.Progress, 0, 100);
                    OfferRingPctText.Text = $"{pct:0}%";
                    OfferRingArc.Data = BuildOfferArcGeometry(pct);
                }
                SetOfferWaveAnimation(offer.IsPendingDecision || offer.IsActive);

                if (offer.IsCompleted && _lastCompletedOfferId != offer.Id)
                {
                    _lastCompletedOfferId = offer.Id;
                    PlayOfferCompletedPop();
                }

                if (offer.IsCompleted && _offerDoneTimer is null)
                {
                    var capturedId = offer.Id;
                    _offerDoneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
                    _offerDoneTimer.Tick += (_, _) =>
                    {
                        _offerDoneTimer?.Stop();
                        _offerDoneTimer = null;
                        _completedOfferDismissedId = capturedId;
                        ReconcileMode(pulseOnChange: false);
                    };
                    _offerDoneTimer.Start();
                }
                else if (!offer.IsCompleted)
                {
                    _offerDoneTimer?.Stop();
                    _offerDoneTimer = null;
                }
            }
        }
        else
        {
            SetOfferWaveAnimation(false);
            _lastCompletedOfferId = null;
            _offerDoneTimer?.Stop();
            _offerDoneTimer = null;
            _completedOfferDismissedId = null;
        }
        UpdateCallUi(s.ActiveCall);
        UpdateBluetoothUi(s.Bluetooth);
    }

    void ApplyToolboxSnapshot(IslandStatusSnapshot s)
    {
        _syncingToolsUi = true;
        try
        {
            bool airPlayOn = (s.Toolbox?.AirPlayEnabled ?? false) || s.AirPlayRunning;
            IslandAirPlayToggle.IsEnabled = true;
            IslandAirPlayToggle.IsChecked = airPlayOn;
            var prevAirPlayRow = AirPlayControlsRow.Visibility;
            AirPlayControlsRow.Visibility = airPlayOn ? Visibility.Visible : Visibility.Collapsed;

            bool castOn = s.Toolbox?.ChromecastEnabled ?? s.ChromecastRunning;
            IslandChromecastToggle.IsEnabled = true;
            IslandChromecastToggle.IsChecked = castOn;
            ExpandedCastTitle.Text = !string.IsNullOrWhiteSpace(s.ChromecastActiveDevice)
                ? $"Casting · {s.ChromecastActiveDevice}"
                : "Android · Chromecast";
            ExpandedCastSubtitle.Text = s.ChromecastRunning
                ? "Receiver active · Cast from Android apps or LAN browser"
                : s.AirPlayRunning || (s.Toolbox?.AirPlayEnabled ?? false) || s.AirDropEnabled
                    ? "Toggle ON to enable Chromecast (turns off Apple AirPlay/AirDrop)"
                    : "Toggle ON to allow Android Chromecast";
            var prevCastRow = CastControlsRow.Visibility;
            CastControlsRow.Visibility = s.ChromecastRunning ? Visibility.Visible : Visibility.Collapsed;
            ExpandedStopCastBtn.Visibility = !string.IsNullOrWhiteSpace(s.ChromecastActiveDevice)
                ? Visibility.Visible : Visibility.Collapsed;
            ExpandedCastUrlText.Text = !string.IsNullOrWhiteSpace(s.Toolbox?.ChromecastCompanionUrl)
                ? s.Toolbox.ChromecastCompanionUrl
                : "LAN Cast & Mirror";

            var prevMirrorBanner = MirrorSwitchBanner.Visibility;
            string mirrorWarn = s.Toolbox?.MirrorSwitchWarning ?? "";
            MirrorSwitchBannerText.Text = mirrorWarn;
            MirrorSwitchBanner.Visibility = !string.IsNullOrWhiteSpace(mirrorWarn) ? Visibility.Visible : Visibility.Collapsed;
            if ((prevMirrorBanner != MirrorSwitchBanner.Visibility ||
                 prevAirPlayRow != AirPlayControlsRow.Visibility ||
                 prevCastRow != CastControlsRow.Visibility) &&
                _mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Mirror)
                ReconcileExpandedImmediate();

            if (s.Toolbox is { } tb)
            {
                bool showCap = tb.ShowCapabilityBanner && tb.Capabilities is { Count: > 0 };
                CapabilityBannerCard.Visibility = showCap ? Visibility.Visible : Visibility.Collapsed;
                if (showCap) CapabilityBadgesList.ItemsSource = tb.Capabilities;

                IslandClock24Btn.IsChecked = tb.ClockUse24Hour;
                IslandClock12Btn.IsChecked = !tb.ClockUse24Hour;
                IslandAutoHideToggle.IsChecked = tb.IslandAutoHide;
                IslandAutoRepairToggle.IsChecked = tb.AutoRepairOnNetworkSwitch;
                IslandStartupToggle.IsChecked = tb.StartOnWindowsStartup;
                IslandCallTuneToggle.IsChecked = tb.IncomingCallTuneEnabled;
                bool btActual = (s.Bluetooth?.BluetoothEnabled ?? true) && (s.Bluetooth?.SystemRadioOn ?? true);
                IslandBluetoothToggle.IsChecked = _btSwitchPendingTarget ?? btActual;
                IslandBluetoothToggle.Tag = ((s.Bluetooth?.IsRadioToggling ?? false) || _btSwitchPendingTarget is not null) ? "Loading" : null;
                IslandSaveFolderText.Text = string.IsNullOrWhiteSpace(tb.SaveFolder)
                    ? "Downloads\\AiroNotch"
                    : tb.SaveFolder;
                IslandVisibilityEveryone.IsChecked = tb.DiscoveryEveryone;
                IslandVisibilityOff.IsChecked = !tb.DiscoveryEveryone;
                IslandAutoAcceptToggle.IsChecked = tb.AutoAccept;
                IslandOriginalMediaToggle.IsChecked = tb.OriginalMedia;

                ClipTabServerToggle.IsChecked = tb.ClipboardEnabled;
                ClipTabQrBtn.IsEnabled = tb.ClipboardEnabled;
                ClipTabQrBtn.Opacity = tb.ClipboardEnabled ? 1.0 : 0.45;
                if (!tb.ClipboardEnabled)
                {
                    _clipQrOpen = false;
                    ClipQrCard.Visibility = Visibility.Collapsed;
                }
                ClipTabEndpointText.Text = !tb.ClipboardEnabled
                    ? "Clipboard Server is Off — toggle switch on right to start"
                    : (string.IsNullOrWhiteSpace(tb.ClipboardEndpointUrl)
                        ? "Wi-Fi clipboard ready"
                        : tb.ClipboardEndpointUrl);
                ClipTabAutoCopyToggle.IsChecked = tb.ClipboardAutoCopy;
                ClipTabAutoOpenToggle.IsChecked = tb.ClipboardAutoOpenLinks;

                IslandClipPinToggle.IsChecked = tb.ClipboardPinEnabled;
                IslandClipPinToggle.IsEnabled = tb.ClipboardEnabled;
                var nextPinVis = tb.ClipboardPinEnabled ? Visibility.Visible : Visibility.Collapsed;
                bool pinVisChanged = IslandClipPinControlsRow.Visibility != nextPinVis;
                IslandClipPinControlsRow.Visibility = nextPinVis;
                IslandClipPinControlsRow.IsEnabled = tb.ClipboardEnabled && tb.ClipboardPinEnabled;
                IslandClipPinControlsRow.Opacity = tb.ClipboardEnabled ? 1.0 : 0.5;
                if (!IslandClipPinBox.IsKeyboardFocused &&
                    !string.Equals(IslandClipPinBox.Text, tb.ClipboardPin, StringComparison.Ordinal))
                {
                    IslandClipPinBox.Text = tb.ClipboardPin ?? "";
                }
                IslandClipRevokeBtn.IsEnabled = tb.ClipboardEnabled && tb.ClipboardAuthSessions > 0;
                IslandClipRevokeBtn.Opacity = tb.ClipboardEnabled && tb.ClipboardAuthSessions > 0 ? 1.0 : 0.45;
                IslandClipPinStatusText.Text = !tb.ClipboardEnabled
                    ? "Turn on Clipboard Server in Clipboard tab first"
                    : tb.ClipboardPinEnabled
                        ? $"{tb.ClipboardAuthSessions} unlocked device{(tb.ClipboardAuthSessions == 1 ? "" : "s")} · 1-time PIN required per browser"
                        : "Off — anyone on Wi-Fi with the link or QR can connect";
                if (pinVisChanged && _mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Tools)
                    ReconcileExpandedImmediate();

                string qrTarget = !string.IsNullOrWhiteSpace(tb.ClipboardQrUrl)
                    ? tb.ClipboardQrUrl
                    : (!string.IsNullOrWhiteSpace(tb.ClipboardPortalUrl) ? tb.ClipboardPortalUrl : tb.ClipboardEndpointUrl);
                ClipQrUrlText.Text = qrTarget;
                if (!string.IsNullOrWhiteSpace(qrTarget) && !string.Equals(_lastQrUrl, qrTarget, StringComparison.Ordinal))
                {
                    _lastQrUrl = qrTarget;
                    try { ClipQrImage.Source = QrWpfHelper.Render(qrTarget, 6); }
                    catch { ClipQrImage.Source = null; }
                }

                var entries = tb.ClipboardEntries ?? [];
                ClipTabEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                ClipTabItemsScroll.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                ClipTabClearBtn.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                var clipKey = string.Join("|", entries.Select(c => $"{c.Id}:{c.Title}"));
                if (clipKey != _clipboardKey)
                {
                    _clipboardKey = clipKey;
                    ClipTabItemsPanel.Children.Clear();
                    for (int idx = 0; idx < entries.Count; idx++)
                        ClipTabItemsPanel.Children.Add(BuildClipboardRow(entries[idx], isLast: idx == entries.Count - 1));
                    if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Clipboard)
                        ReconcileExpandedImmediate();
                }

                var plugins = tb.Plugins ?? [];
                IslandPluginsEmptyText.Visibility = plugins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                var pluginsKey = string.Join("|", plugins.Select(p => $"{p.Id}:{p.Enabled}:{p.State}:{p.PeerCount}:{p.Error}"));
                if (pluginsKey != _pluginsKey)
                {
                    _pluginsKey = pluginsKey;
                    IslandPluginsPanel.Children.Clear();
                    for (int idx = 0; idx < plugins.Count; idx++)
                        IslandPluginsPanel.Children.Add(BuildPluginRow(plugins[idx], isLast: idx == plugins.Count - 1));
                    if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Tools)
                        ReconcileExpandedImmediate();
                }

                if (IslandRepairStatusText is not null)
                {
                    IslandRepairStatusText.Text = !string.IsNullOrWhiteSpace(tb.RepairStatusText)
                        ? tb.RepairStatusText
                        : "Restart Bluetooth, Wi-Fi, or all services live";
                }

                if (tb.IsServiceRepairing)
                {
                    IslandServiceBtn.Content = "Working…";
                    IslandServiceBtn.IsEnabled = false;
                    IslandServiceBtn.Visibility = Visibility.Visible;
                }
                else if (tb.NeedsServiceInstall)
                {
                    IslandServiceBtn.Content = "Enable";
                    IslandServiceBtn.IsEnabled = true;
                    IslandServiceBtn.Visibility = Visibility.Visible;
                }
                else if (tb.NeedsServiceRepair)
                {
                    IslandServiceBtn.Content = "Repair";
                    IslandServiceBtn.IsEnabled = true;
                    IslandServiceBtn.Visibility = Visibility.Visible;
                }
                else
                {
                    IslandServiceBtn.IsEnabled = true;
                    IslandServiceBtn.Visibility = Visibility.Collapsed;
                }
            }
        }
        finally
        {
            _syncingToolsUi = false;
        }
    }

    UIElement BuildPluginRow(IslandPluginItem plugin, bool isLast = false)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 5),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 7,
            Height = 7,
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        string dotRes = plugin.State switch
        {
            "Running" => "NotchSuccess",
            "Error" => "NotchDanger",
            "Starting" => "NotchAccent",
            _ => "NotchTextMuted"
        };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotRes);
        Grid.SetColumn(dot, 0);
        grid.Children.Add(dot);

        var info = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var titleTxt = new TextBlock
        {
            Text = $"{plugin.Name} · v{plugin.Version}",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchText");

        var brandsText = plugin.Brands.Count > 0 ? string.Join(" · ", plugin.Brands.Take(4)) : plugin.Category;
        var stateLine = !string.IsNullOrWhiteSpace(plugin.Error)
            ? $"Error: {plugin.Error}"
            : $"{plugin.State}" + (plugin.PeerCount > 0 ? $" · {plugin.PeerCount} device{(plugin.PeerCount == 1 ? "" : "s")}" : "") + $" · {brandsText}";
        var subTxt = new TextBlock
        {
            Text = stateLine,
            FontSize = 9.5,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        subTxt.SetResourceReference(TextBlock.ForegroundProperty,
            !string.IsNullOrWhiteSpace(plugin.Error) ? "NotchDanger" : "NotchTextSub");

        info.Children.Add(titleTxt);
        info.Children.Add(subTxt);
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!plugin.IsBuiltIn)
        {
            var rm = new Button
            {
                Style = (Style)FindResource("DangerPill"),
                Content = "Remove",
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 9.5,
                Margin = new Thickness(0, 0, 6, 0),
            };
            rm.Click += (_, ev) =>
            {
                ev.Handled = true;
                PulseBounce(1.02);
                _callbacks.UninstallPlugin?.Invoke(plugin.Id);
            };
            right.Children.Add(rm);
        }

        var sw = new CheckBox
        {
            Style = (Style)FindResource("AppleSwitch"),
            IsChecked = plugin.Enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sw.Click += (_, ev) =>
        {
            ev.Handled = true;
            _callbacks.TogglePluginEnabled?.Invoke(plugin.Id, sw.IsChecked == true);
            PulseBounce(1.02);
        };
        right.Children.Add(sw);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        card.Child = grid;
        return card;
    }

    UIElement BuildClipboardRow(IslandClipboardEntry entry, bool isLast = false)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 5),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string glyph = entry.Kind switch
        {
            "Link" => "\uE71B",
            "Image" => "\uEB9F",
            "File" => "\uE8A5",
            _ => "\uE8C8",
        };
        var badge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        badge.SetResourceReference(Border.BackgroundProperty, entry.Source == "iPhone" ? "NotchAccentSubtle" : "NotchChipBg");
        var badgeIcon = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        badgeIcon.SetResourceReference(TextBlock.ForegroundProperty, entry.Source == "iPhone" ? "NotchAccent" : "NotchTextSub");
        badge.Child = badgeIcon;
        Grid.SetColumn(badge, 0);
        grid.Children.Add(badge);

        var textCol = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var cleanTitle = string.IsNullOrWhiteSpace(entry.Title)
            ? "(Empty)"
            : entry.Title.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        var titleTxt = new TextBlock
        {
            Text = cleanTitle,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchText");
        var subTxt = new TextBlock
        {
            Text = entry.Subtitle,
            FontSize = 9.5,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        subTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextMuted");
        textCol.Children.Add(titleTxt);
        textCol.Children.Add(subTxt);
        Grid.SetColumn(textCol, 1);
        grid.Children.Add(textCol);

        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var copyBtn = new Button
        {
            Style = (Style)FindResource("PillBtn"),
            Content = "Copy",
            Padding = new Thickness(9, 3, 9, 3),
            FontSize = 10,
            Margin = new Thickness(0, 0, entry.CanOpen ? 5 : 0, 0),
        };
        copyBtn.Click += (_, ev) => { ev.Handled = true; PulseBounce(1.02); _callbacks.CopyClipboardEntry?.Invoke(entry.Id); };
        btns.Children.Add(copyBtn);

        if (entry.CanOpen)
        {
            var openBtn = new Button
            {
                Style = (Style)FindResource("AccentPill"),
                Content = "Open",
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 10,
            };
            openBtn.Click += (_, ev) => { ev.Handled = true; PulseBounce(1.02); _callbacks.OpenClipboardEntry?.Invoke(entry.Id); };
            btns.Children.Add(openBtn);
        }
        Grid.SetColumn(btns, 2);
        grid.Children.Add(btns);

        card.Child = grid;
        return card;
    }

    void SetOfferWaveAnimation(bool active)
    {
        if (_headless || OfferRipple1Scale is null || OfferRipple2Scale is null) return;
        if (active && !_offerWaveAnim)
        {
            _offerWaveAnim = true;
            StartWave(OfferRipple1, OfferRipple1Scale, 0);
            StartWave(OfferRipple2, OfferRipple2Scale, 550);
        }
        else if (!active && _offerWaveAnim)
        {
            _offerWaveAnim = false;
            OfferRipple1.BeginAnimation(OpacityProperty, null);
            OfferRipple2.BeginAnimation(OpacityProperty, null);
            OfferRipple1Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            OfferRipple1Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            OfferRipple2Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            OfferRipple2Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            OfferRipple1.Opacity = 0;
            OfferRipple2.Opacity = 0;
        }

        static void StartWave(UIElement ring, ScaleTransform sc, int delayMs)
        {
            var dur = TimeSpan.FromMilliseconds(1150);
            var begin = TimeSpan.FromMilliseconds(delayMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.75, 1.55, dur) { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.75, 1.55, dur) { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            ring.BeginAnimation(OpacityProperty, new DoubleAnimation(0.68, 0.0, dur) { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        }
    }

    void PlayOfferCompletedPop()
    {
        if (_headless || OfferDonePop is null || OfferBadgeScale is null) return;
        var bounce = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };
        var pop = new DoubleAnimation(0.4, 1.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = bounce };
        OfferDonePop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        OfferDonePop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        var badgePop = new DoubleAnimationUsingKeyFrames();
        badgePop.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110))));
        badgePop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(300)), bounce));
        OfferBadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, badgePop);
        OfferBadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, badgePop);
        PulseBounce(1.05);
    }

    static Geometry BuildOfferArcGeometry(double pct)
    {
        double clamped = Math.Clamp(pct, 0, 100);
        var g = new StreamGeometry();
        if (clamped <= 0.1) return g;
        double cx = 21, cy = 21, rad = 18;
        if (clamped >= 99.9)
        {
            using var ctx = g.Open();
            ctx.BeginFigure(new Point(cx, cy - rad), false, false);
            ctx.ArcTo(new Point(cx, cy + rad), new Size(rad, rad), 0, false, SweepDirection.Clockwise, true, false);
            ctx.ArcTo(new Point(cx, cy - rad), new Size(rad, rad), 0, false, SweepDirection.Clockwise, true, false);
            return g;
        }
        double angleRad = (clamped / 100.0) * 2.0 * Math.PI - Math.PI / 2.0;
        var start = new Point(cx, cy - rad);
        var end = new Point(cx + rad * Math.Cos(angleRad), cy + rad * Math.Sin(angleRad));
        bool large = clamped > 50.0;
        using (var c = g.Open())
        {
            c.BeginFigure(start, false, false);
            c.ArcTo(end, new Size(rad, rad), 0, large, SweepDirection.Clockwise, true, false);
        }
        return g;
    }

    void ApplyWifiSnapshot(IslandWifiSnapshot? w)
    {
        if (w is null)
        {
            _wifiSwitchPendingTarget = null;
            _syncingWifiToggle = true;
            WifiMasterSwitch.IsChecked = true;
            WifiMasterSwitch.Tag = null;
            _syncingWifiToggle = false;
            WifiScanBtn.IsEnabled = true;
            WifiHiddenToggleBtn.IsEnabled = true;
            WifiEmptyLabel.Text = "No nearby Wi-Fi networks yet — click Scan to refresh.";
            WifiSsidLabel.Text = "Scanning Wi-Fi...";
            WifiStatusLabel.Text = "Querying adapter state";
            WifiMetaLabel.Text = "";
            WifiDisconnectBtn.Visibility = Visibility.Collapsed;
            WifiAlertBox.Visibility = Visibility.Collapsed;
            WifiEmptyText.Visibility = Visibility.Visible;
            _nearbyScanTimer?.Stop();
        SetNearbyScanAnimation(false);
        SetWifiScanAnimation(false);
            SetHeroPulseAnimation(false);
            return;
        }

        bool wifiToggling = w.IsRadioToggling;
        if (_wifiSwitchPendingTarget is bool wifiTarget)
        {
            bool timedOut = _clock.ElapsedMilliseconds - _wifiSwitchPendingSinceMs > 4000;
            if ((w.SystemWifiOn == wifiTarget && !w.IsRadioToggling) || timedOut)
                _wifiSwitchPendingTarget = null;
            else
                wifiToggling = true;
        }
        bool shownWifiOn = _wifiSwitchPendingTarget ?? w.SystemWifiOn;
        _syncingWifiToggle = true;
        WifiMasterSwitch.IsChecked = shownWifiOn;
        WifiMasterSwitch.Tag = wifiToggling ? "Loading" : null;
        _syncingWifiToggle = false;

        if (!w.SystemWifiOn)
        {
            _wifiPendingJoinSsid = null;
            WifiScanBtn.IsEnabled = false;
            WifiScanLabel.Text = "Scan";
            WifiHiddenToggleBtn.IsEnabled = false;
            WifiHiddenForm.Visibility = Visibility.Collapsed;
            SetWifiScanAnimation(false);
            SetHeroPulseAnimation(false);
            WifiHeroChip.SetResourceReference(Border.BackgroundProperty, "NotchDangerBg");
            WifiHeroIcon.SetResourceReference(TextBlock.ForegroundProperty, "NotchDanger");
            WifiSsidLabel.Text = "System Wi-Fi is Off";
            WifiStatusLabel.Text = "Turn on the switch to connect to networks";
            WifiMetaLabel.Text = "";
            WifiDisconnectBtn.Visibility = Visibility.Collapsed;
            WifiAlertBox.Visibility = Visibility.Collapsed;
            _wifiNetworksKey = "__wifi_off__";
            WifiNetworksPanel.Children.Clear();
            WifiEmptyLabel.Text = "System Wi-Fi is Off — turn on switch above to scan.";
            WifiEmptyText.Visibility = Visibility.Visible;
            return;
        }

        WifiHiddenToggleBtn.IsEnabled = true;
        WifiEmptyLabel.Text = "No nearby Wi-Fi networks yet — click Scan to refresh.";

        if (w.WifiStatus is "connected" or "failed")
            _wifiPendingJoinSsid = null;

        WifiScanBtn.IsEnabled = !w.Scanning;
        WifiScanLabel.Text = w.Scanning ? "Scanning" : "Scan";
        SetWifiScanAnimation(w.Scanning);
        SetHeroPulseAnimation(w.WifiStatus == "connecting" || !string.IsNullOrEmpty(_wifiPendingJoinSsid));

        if (w.WifiStatus == "connected")
        {
            WifiHeroChip.SetResourceReference(Border.BackgroundProperty, "NotchSuccessSubtle");
            WifiHeroIcon.SetResourceReference(TextBlock.ForegroundProperty, "NotchSuccess");
            WifiSsidLabel.Text = string.IsNullOrWhiteSpace(w.Ssid) ? "Wi-Fi Connected" : w.Ssid;
            WifiStatusLabel.Text = "Connected";
            var metaParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(w.SecurityText)) metaParts.Add(w.SecurityText);
            if (!string.IsNullOrWhiteSpace(w.IpAddress)) metaParts.Add(w.IpAddress);
            WifiMetaLabel.Text = string.Join(" · ", metaParts);
            WifiDisconnectBtn.Visibility = Visibility.Visible;
        }
        else if (w.WifiStatus == "connecting" || !string.IsNullOrEmpty(_wifiPendingJoinSsid))
        {
            var joiningName = !string.IsNullOrWhiteSpace(w.Ssid) ? w.Ssid : (_wifiPendingJoinSsid ?? "network");
            WifiHeroChip.SetResourceReference(Border.BackgroundProperty, "NotchAccentSubtle");
            WifiHeroIcon.SetResourceReference(TextBlock.ForegroundProperty, "NotchAccent");
            WifiSsidLabel.Text = $"Joining {joiningName}...";
            WifiStatusLabel.Text = "Connecting...";
            WifiMetaLabel.Text = "Authenticating wireless link";
            WifiDisconnectBtn.Visibility = Visibility.Collapsed;
        }
        else if (w.WifiStatus == "failed")
        {
            WifiHeroChip.SetResourceReference(Border.BackgroundProperty, "NotchDangerSubtle");
            WifiHeroIcon.SetResourceReference(TextBlock.ForegroundProperty, "NotchDanger");
            WifiSsidLabel.Text = string.IsNullOrWhiteSpace(w.Ssid) ? "Connection Failed" : w.Ssid;
            WifiStatusLabel.Text = "Check password or frequency band";
            WifiMetaLabel.Text = "";
            WifiDisconnectBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            WifiHeroChip.SetResourceReference(Border.BackgroundProperty, "NotchChipBg");
            WifiHeroIcon.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextSub");
            WifiSsidLabel.Text = "Not Connected";
            WifiStatusLabel.Text = w.CardCannotKeepWifi
                ? "Single-radio card drops Wi-Fi while AirDrop is on"
                : "Select a nearby network to connect";
            WifiMetaLabel.Text = "";
            WifiDisconnectBtn.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(w.WifiError))
        {
            WifiAlertText.Text = w.WifiError;
            WifiAlertBox.Visibility = Visibility.Visible;
        }
        else if (w.ConcurrentFallback == "no-5ghz")
        {
            WifiAlertText.Text = "This adapter uses Windows Wi-Fi mode for 2.4 GHz networks.";
            WifiAlertBox.Visibility = Visibility.Visible;
        }
        else
        {
            WifiAlertBox.Visibility = Visibility.Collapsed;
        }

        var keyParts = new List<string>(w.Networks.Count + 3)
        {
            _wifiExpandedSsid ?? "",
            _wifiPasswordNeededSsid ?? "",
            _wifiPendingJoinSsid ?? "",
        };
        foreach (var n in w.Networks)
            keyParts.Add($"{n.Ssid}|{n.Dbm}|{n.Security}|{n.Saved}|{n.Auto}|{n.Connected}");
        string key = string.Join(";", keyParts);

        if (!_editingInput && key != _wifiNetworksKey)
        {
            _wifiNetworksKey = key;
            WifiNetworksPanel.Children.Clear();
            foreach (var net in w.Networks)
                WifiNetworksPanel.Children.Add(BuildWifiNetworkRow(net));
        }

        WifiEmptyText.Visibility = w.Networks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    UIElement BuildWifiNetworkRow(IslandWifiNetworkItem net)
    {
        bool expanded = string.Equals(_wifiExpandedSsid, net.Ssid, StringComparison.Ordinal);
        bool joiningThis = string.Equals(_wifiPendingJoinSsid, net.Ssid, StringComparison.Ordinal);
        bool unsupported = net.Security is "802.1x" or "wep";

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 0, 0, 5),
            Padding = new Thickness(11, 8, 11, 8),
            BorderThickness = new Thickness(1),
            Cursor = net.Connected || unsupported ? Cursors.Arrow : Cursors.Hand,
        };
        card.SetResourceReference(Border.BackgroundProperty, net.Connected ? "NotchSuccessSubtle" : "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");

        var outer = new StackPanel();
        card.Child = outer;

        void ActivateRow()
        {
            if (net.Connected || unsupported) return;
            _wifiPasswordNeededSsid = null;
            if (net.Saved || net.Open)
            {
                _wifiPendingJoinSsid = net.Ssid;
                _wifiNetworksKey = null;
                if (_snapshot?.Wifi is not null) ApplyWifiSnapshot(_snapshot.Wifi);
                _callbacks.WifiConnect?.Invoke(net.Ssid, null, null, false);
            }
            else
            {
                _wifiExpandedSsid = expanded ? null : net.Ssid;
                _wifiNetworksKey = null;
                if (_snapshot?.Wifi is not null) ApplyWifiSnapshot(_snapshot.Wifi);
                ReconcileExpandedImmediate();
            }
        }

        var row = new DockPanel { Background = Brushes.Transparent };
        row.MouseLeftButtonUp += (_, _) => ActivateRow();

        var rightInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(rightInfo, Dock.Right);

        if (net.Connected)
        {
            var pill = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 6, 0) };
            pill.SetResourceReference(Border.BackgroundProperty, "NotchSuccessSubtle");
            var pillTxt = new TextBlock { Text = "Connected", FontSize = 10, FontWeight = FontWeights.SemiBold };
            pillTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchSuccess");
            pill.Child = pillTxt;
            rightInfo.Children.Add(pill);
        }
        else if (joiningThis)
        {
            var pillTxt = new TextBlock { Text = "Connecting...", FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            pillTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchAccent");
            rightInfo.Children.Add(pillTxt);
        }
        else if (!unsupported)
        {
            if (net.Saved)
            {
                var forgetQuick = new Button
                {
                    Style = (Style)FindResource("IconButton"),
                    Width = 22,
                    Height = 22,
                    FontSize = 10.5,
                    Content = "\uE74D",
                    ToolTip = "Forget this network",
                    Margin = new Thickness(0, 0, 4, 0),
                };
                forgetQuick.MouseLeftButtonUp += (_, ev) => ev.Handled = true;
                forgetQuick.Click += (_, ev) => { ev.Handled = true; _wifiNetworksKey = null; _callbacks.WifiForget?.Invoke(net.Ssid); };
                rightInfo.Children.Add(forgetQuick);
            }

            var connectBtn = new Button
            {
                Style = (Style)FindResource("PillBtn"),
                Content = expanded ? "Close" : "Connect",
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 10,
                Margin = new Thickness(0, 0, 6, 0),
            };
            connectBtn.MouseLeftButtonUp += (_, ev) => ev.Handled = true;
            connectBtn.Click += (_, ev) => { ev.Handled = true; ActivateRow(); };
            rightInfo.Children.Add(connectBtn);
        }

        if (!net.Open)
        {
            var lockGlyph = new TextBlock
            {
                Text = "\uE72E",
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0),
            };
            lockGlyph.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextMuted");
            rightInfo.Children.Add(lockGlyph);
        }

        var secTxt = new TextBlock
        {
            Text = net.SecurityText,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        secTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextMuted");
        rightInfo.Children.Add(secTxt);

        var sigGlyph = new TextBlock
        {
            Text = net.BarsGlyph,
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sigGlyph.SetResourceReference(TextBlock.ForegroundProperty, net.Connected ? "NotchSuccess" : "NotchTextSub");
        rightInfo.Children.Add(sigGlyph);
        row.Children.Add(rightInfo);

        var nameBlock = new TextBlock
        {
            Text = net.Ssid,
            FontSize = 12,
            FontWeight = net.Connected ? FontWeights.SemiBold : FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameBlock.SetResourceReference(TextBlock.ForegroundProperty, unsupported ? "NotchTextMuted" : "NotchText");
        row.Children.Add(nameBlock);
        outer.Children.Add(row);

        if (expanded)
        {
            var drawer = new StackPanel { Margin = new Thickness(0, 8, 0, 2) };
            bool revealed = false;
            bool syncing = false;

            var pwdBox = new PasswordBox
            {
                Style = (Style)FindResource("IslandPasswordBox"),
            };
            var plainBox = new TextBox
            {
                Style = (Style)FindResource("IslandTextBox"),
                Visibility = Visibility.Collapsed,
            };
            var hintBlock = new TextBlock
            {
                Text = "Enter Wi-Fi password...",
                FontSize = 11.5,
                Margin = new Thickness(13, 0, 34, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            hintBlock.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextMuted");

            pwdBox.PasswordChanged += (_, _) =>
            {
                hintBlock.Visibility = string.IsNullOrEmpty(pwdBox.Password) ? Visibility.Visible : Visibility.Collapsed;
                if (syncing) return;
                syncing = true;
                plainBox.Text = pwdBox.Password;
                syncing = false;
            };
            plainBox.TextChanged += (_, _) =>
            {
                hintBlock.Visibility = string.IsNullOrEmpty(plainBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                if (syncing) return;
                syncing = true;
                pwdBox.Password = plainBox.Text;
                syncing = false;
            };

            pwdBox.PreviewMouseLeftButtonDown += Input_PreviewMouseLeftButtonDown;
            plainBox.PreviewMouseLeftButtonDown += Input_PreviewMouseLeftButtonDown;
            pwdBox.GotFocus += Input_GotFocus;
            plainBox.GotFocus += Input_GotFocus;
            pwdBox.LostFocus += Input_LostFocus;
            plainBox.LostFocus += Input_LostFocus;

            var eyeBtn = new Button
            {
                Style = (Style)FindResource("IconButton"),
                HorizontalAlignment = HorizontalAlignment.Right,
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 3, 0),
                Content = "\uE7B3",
                ToolTip = "Show / Hide Password",
            };
            eyeBtn.Click += (_, _) =>
            {
                revealed = !revealed;
                if (revealed)
                {
                    plainBox.Text = pwdBox.Password;
                    pwdBox.Visibility = Visibility.Collapsed;
                    plainBox.Visibility = Visibility.Visible;
                    plainBox.Focus();
                    plainBox.CaretIndex = plainBox.Text.Length;
                }
                else
                {
                    pwdBox.Password = plainBox.Text;
                    plainBox.Visibility = Visibility.Collapsed;
                    pwdBox.Visibility = Visibility.Visible;
                    pwdBox.Focus();
                }
            };

            var inputGrid = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            inputGrid.Children.Add(pwdBox);
            inputGrid.Children.Add(plainBox);
            inputGrid.Children.Add(hintBlock);
            inputGrid.Children.Add(eyeBtn);

            var auto = new CheckBox
            {
                Style = (Style)FindResource("AppleSwitch"),
                IsChecked = true,
            };
            var autoLbl = new TextBlock
            {
                Text = "Auto-join",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            autoLbl.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextSub");
            var autoRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            autoRow.Children.Add(auto);
            autoRow.Children.Add(autoLbl);

            void SubmitJoin()
            {
                var p = revealed ? plainBox.Text : pwdBox.Password;
                _wifiPasswordNeededSsid = null;
                _wifiPendingJoinSsid = net.Ssid;
                _wifiExpandedSsid = null;
                _wifiNetworksKey = null;
                ExitInputFocus();
                if (_snapshot?.Wifi is not null) ApplyWifiSnapshot(_snapshot.Wifi);
                _callbacks.WifiConnect?.Invoke(net.Ssid, p, auto.IsChecked == true, false);
                ReconcileExpandedImmediate();
            }

            void HandleKey(object s, KeyEventArgs args)
            {
                if (args.Key == Key.Enter) { SubmitJoin(); args.Handled = true; }
                else if (args.Key == Key.Escape)
                {
                    _wifiExpandedSsid = null;
                    _wifiPasswordNeededSsid = null;
                    _wifiNetworksKey = null;
                    ExitInputFocus();
                    if (_snapshot?.Wifi is not null) ApplyWifiSnapshot(_snapshot.Wifi);
                    ReconcileExpandedImmediate();
                    args.Handled = true;
                }
            }
            pwdBox.KeyDown += HandleKey;
            plainBox.KeyDown += HandleKey;

            var cancelBtn = new Button
            {
                Style = (Style)FindResource("PillBtn"),
                Content = "Cancel",
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 0),
            };
            cancelBtn.Click += (_, _) =>
            {
                _wifiExpandedSsid = null;
                _wifiPasswordNeededSsid = null;
                _wifiNetworksKey = null;
                ExitInputFocus();
                if (_snapshot?.Wifi is not null) ApplyWifiSnapshot(_snapshot.Wifi);
                ReconcileExpandedImmediate();
            };

            var joinBtn = new Button
            {
                Style = (Style)FindResource("AccentPill"),
                Content = "Connect",
                Padding = new Thickness(13, 4, 13, 4),
                FontSize = 11,
            };
            joinBtn.Click += (_, _) => SubmitJoin();

            var btnGroup = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(btnGroup, Dock.Right);
            btnGroup.Children.Add(cancelBtn);
            btnGroup.Children.Add(joinBtn);

            var controls = new DockPanel();
            controls.Children.Add(btnGroup);
            controls.Children.Add(autoRow);

            if (string.Equals(_wifiPasswordNeededSsid, net.Ssid, StringComparison.Ordinal))
            {
                var warn = new TextBlock
                {
                    Text = "Saved password failed — enter the Wi-Fi password:",
                    FontSize = 10.5,
                    Margin = new Thickness(0, 0, 0, 5),
                };
                warn.SetResourceReference(TextBlock.ForegroundProperty, "NotchWarning");
                drawer.Children.Add(warn);
            }
            drawer.Children.Add(inputGrid);
            drawer.Children.Add(controls);

            if (!_headless)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                drawer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
                card.Loaded += (_, _) => card.BringIntoView();
            }
            outer.Children.Add(drawer);

            if (string.Equals(_wifiPasswordNeededSsid, net.Ssid, StringComparison.Ordinal))
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_headless && _hwnd != IntPtr.Zero)
                        IslandNative.SetFocusable(_hwnd, true);
                    pwdBox.Focus();
                }), DispatcherPriority.Input);
            }
        }

        return card;
    }

    void AnimateSpinIcon(RotateTransform? target, bool active, ref bool animFlag, int periodMs)
    {
        if (_headless || target is null) return;
        if (active && !animFlag)
        {
            animFlag = true;
            target.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(periodMs))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                });
        }
        else if (!active && animFlag)
        {
            animFlag = false;
            target.BeginAnimation(RotateTransform.AngleProperty, null);
        }
    }

    void SetWifiScanAnimation(bool scanning) =>
        AnimateSpinIcon(WifiScanRotate, scanning, ref _wifiScanningAnim, 850);

    static bool IsAirDropStarting(IslandStatusSnapshot s) =>
        !s.IsQuickShareMode && s.AirDropEnabled && !s.RadioOn &&
        string.Equals(s.Wifi?.Radio, "starting", StringComparison.OrdinalIgnoreCase);

    void UpdateExpandedNoPeersHint()
    {
        if (ExpandedNoPeersHint is null || _snapshot is not { } s) return;
        ExpandedNoPeersHint.Text = !s.IsActiveServiceEnabled
            ? (s.IsQuickShareMode
                ? "Nearby Share is Off — toggle switch above to start"
                : "AirDrop is Off — toggle switch above to start")
            : IsAirDropStarting(s)
                ? "Activating AirDrop & syncing Wi-Fi..."
                : (s.IsQuickShareMode && !s.QuickShareRunning)
                    ? "Starting Nearby Share..."
                    : _nearbyScanning
                        ? (s.IsQuickShareMode
                            ? "Scanning nearby Android devices..."
                            : "Scanning nearby Apple devices...")
                        : (s.IsQuickShareMode
                            ? "Android: Nearby / Quick Share → Everyone · or drop files here"
                            : "iPhone: AirDrop Everyone for 10m · or drop files here");
    }

    void SetNearbyScanAnimation(bool scanning)
    {
        _nearbyScanning = scanning;
        bool starting = _snapshot is not null && (IsAirDropStarting(_snapshot) || (_snapshot.IsQuickShareMode && _snapshot.IsActiveServiceEnabled && !_snapshot.QuickShareRunning));
        bool spin = scanning || starting;
        if (DropScanLabel is not null)
            DropScanLabel.Text = starting ? "Starting…" : (scanning ? "Scanning" : "Scan");
        if (ScanNearbyBtn is not null)
        {
            bool enabled = _snapshot?.IsActiveServiceEnabled ?? true;
            ScanNearbyBtn.IsEnabled = enabled && !spin;
            ScanNearbyBtn.Opacity = !enabled ? 0.42 : (spin ? 0.86 : 1.0);
        }
        UpdateExpandedNoPeersHint();
        AnimateSpinIcon(DropScanRotate, spin, ref _nearbyScanningAnim, 680);
        bool showRadar = _activeTab == IslandHubTab.Drop && _snapshot?.Peers.Count == 0 && _userExpanded;
        SetRadarPulseAnimation(showRadar);
    }

    void OnNearbyScanTimerTick(object? sender, EventArgs e)
    {
        _nearbyScanTimer?.Stop();
        SetNearbyScanAnimation(false);
    }

    void SetHeroPulseAnimation(bool connecting)
    {
        if (_headless || WifiHeroPulse is null) return;
        if (connecting && !_wifiConnectingAnim)
        {
            _wifiConnectingAnim = true;
            var anim = new DoubleAnimation(1.0, 1.18, TimeSpan.FromMilliseconds(550))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            WifiHeroPulse.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            WifiHeroPulse.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
        else if (!connecting && _wifiConnectingAnim)
        {
            _wifiConnectingAnim = false;
            WifiHeroPulse.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            WifiHeroPulse.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }
    }

    void SetRadarPulseAnimation(bool active)
    {
        if (_headless || RadarRing1Scale is null) return;
        bool wantFast = _nearbyScanning;
        if (active && (!_radarPulseAnim || _radarPulseFast != wantFast))
        {
            _radarPulseAnim = true;
            _radarPulseFast = wantFast;
            RadarRing1.Opacity = wantFast ? 0.72 : 0.35;
            var anim = new DoubleAnimation(wantFast ? 0.78 : 0.86, wantFast ? 1.36 : 1.24,
                TimeSpan.FromMilliseconds(wantFast ? 460 : 1100))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            RadarRing1Scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            RadarRing1Scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
        else if (!active && _radarPulseAnim)
        {
            _radarPulseAnim = false;
            _radarPulseFast = false;
            RadarRing1.Opacity = 0.35;
            RadarRing1Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            RadarRing1Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }
    }

    void SetEqBarsAnimation(bool active)
    {
        if (_headless || EqBar1 is null || EqBar2 is null || EqBar3 is null) return;
        if (active && !_eqBarsAnim)
        {
            _eqBarsAnim = true;
            StartBar(EqBar1, 4, 13, 420);
            StartBar(EqBar2, 6, 14, 340);
            StartBar(EqBar3, 3, 12, 480);
        }
        else if (!active && _eqBarsAnim)
        {
            _eqBarsAnim = false;
            EqBar1.BeginAnimation(HeightProperty, null);
            EqBar2.BeginAnimation(HeightProperty, null);
            EqBar3.BeginAnimation(HeightProperty, null);
        }

        static void StartBar(FrameworkElement bar, double from, double to, int ms)
        {
            bar.BeginAnimation(HeightProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
        }
    }

    void ReconcileMode(bool pulseOnChange)
    {
        var desired = ResolveDesiredMode();
        bool changed = desired != _mode;
        _mode = desired;
        ApplyModeVisuals(desired);

        if (desired != IslandDisplayMode.Compact || changed)
            ResetCompactIdle(restoreOpacity: !_fullscreenMuted);

        if (desired != IslandDisplayMode.Compact)
        {
            _scaleXSpring.Target = 1.0;
            _scaleYSpring.Target = 1.0;
            ReleasePull();
            FadeShine(0, 140);
        }

        var (tw, th) = MeasureTargetSize(desired);
        _widthSpring.Target = tw;
        _heightSpring.Target = th;

        if (changed || pulseOnChange)
        {
            WakeFromYield();
            if (!_fullscreenMuted) Opacity = 1.0;
            PulseBounce(changed ? 1.042 : 1.028);
        }
        EnsureRendering();
    }

    IslandDisplayMode ResolveDesiredMode()
    {
        if (_draggingOver) return IslandDisplayMode.DropTarget;
        if (_snapshot?.ActiveOffer is { } offer && offer.Id != _completedOfferDismissedId &&
            (offer.IsPendingDecision || offer.IsActive || offer.IsCompleted))
            return IslandDisplayMode.IncomingOffer;
        if (_userExpanded) return IslandDisplayMode.Expanded;
        if (_snapshot?.ActiveCall is not null && !_callMinimizedToCompact)
            return IslandDisplayMode.PhoneCall;
        if (_otpNoticeActive)
            return IslandDisplayMode.OtpAlert;
        if (_snapshot?.SendActive == true) return IslandDisplayMode.OutgoingTransfer;
        if (_clipboardNotice is not null) return IslandDisplayMode.ClipboardNotice;
        if (_toastTimer is { IsEnabled: true }) return IslandDisplayMode.DeviceFoundToast;
        return IslandDisplayMode.Compact;
    }

    void ApplyModeVisuals(IslandDisplayMode mode)
    {
        PanelCompact.Visibility = mode == IslandDisplayMode.Compact ? Visibility.Visible : Visibility.Collapsed;
        PanelToast.Visibility = mode == IslandDisplayMode.DeviceFoundToast ? Visibility.Visible : Visibility.Collapsed;
        PanelOffer.Visibility = mode == IslandDisplayMode.IncomingOffer ? Visibility.Visible : Visibility.Collapsed;
        PanelSending.Visibility = mode == IslandDisplayMode.OutgoingTransfer ? Visibility.Visible : Visibility.Collapsed;
        PanelClipboard.Visibility = mode == IslandDisplayMode.ClipboardNotice ? Visibility.Visible : Visibility.Collapsed;
        PanelDrop.Visibility = mode == IslandDisplayMode.DropTarget ? Visibility.Visible : Visibility.Collapsed;
        PanelPhoneCall.Visibility = mode == IslandDisplayMode.PhoneCall ? Visibility.Visible : Visibility.Collapsed;
        PanelOtp.Visibility = mode == IslandDisplayMode.OtpAlert ? Visibility.Visible : Visibility.Collapsed;
        PanelExpanded.Visibility = mode == IslandDisplayMode.Expanded ? Visibility.Visible : Visibility.Collapsed;
    }

    (double Width, double Height) MeasureTargetSize(IslandDisplayMode mode) => mode switch
    {
        IslandDisplayMode.Compact => MeasureCompactSize(),
        IslandDisplayMode.DeviceFoundToast => (340, 54),
        IslandDisplayMode.OutgoingTransfer => (376, 82),
        IslandDisplayMode.ClipboardNotice => (416, 72),
        IslandDisplayMode.DropTarget => (420, 114),
        IslandDisplayMode.IncomingOffer => (444, OfferProgressBar.Visibility == Visibility.Visible ? 134 : 114),
        IslandDisplayMode.PhoneCall => (476, 66),
        IslandDisplayMode.OtpAlert => (368, 66),
        IslandDisplayMode.Expanded => MeasureExpandedSize(),
        _ => MeasureCompactSize(),
    };

    (double Width, double Height) MeasureCompactSize()
    {
        if (PanelCompact is null) return (136, 34);
        PanelCompact.InvalidateMeasure();
        PanelCompact.UpdateLayout();
        PanelCompact.Measure(new Size(520, 34));
        double maxW = _compactServiceNotice is { ShowRetry: true } or { IsConnecting: true } ? 500 : 440;
        double w = Math.Clamp(Math.Ceiling(PanelCompact.DesiredSize.Width), 104, maxW);
        return (w, 34);
    }

    void DetectServiceTransition(IslandStatusSnapshot s)
    {
        bool airDropOn = !s.IsQuickShareMode && s.AirDropEnabled;
        bool quickShareOn = s.IsQuickShareMode && s.QuickShareEnabled;
        bool airPlayOn = (s.Toolbox?.AirPlayEnabled ?? false) || s.AirPlayRunning;
        bool castOn = (s.Toolbox?.ChromecastEnabled ?? false) || s.ChromecastRunning;

        if (!_hasServiceSnapshot)
        {
            _hasServiceSnapshot = true;
            _lastAirDropOn = airDropOn;
            _lastQuickShareOn = quickShareOn;
            _lastAirPlayOn = airPlayOn;
            _lastChromecastOn = castOn;

            CompactServiceNotice? initial = airDropOn
                ? new("AirDrop : ON", BrandIconKind.AirDrop, "NotchAccent", true)
                : quickShareOn
                    ? new("Nearby Share : ON", BrandIconKind.QuickShare, "NotchSuccess", true)
                    : airPlayOn
                        ? new("AirPlay : ON", BrandIconKind.AirPlay, "NotchAccent", true)
                        : castOn
                            ? new("Chromecast : ON", BrandIconKind.Chromecast, "NotchSuccess", true)
                            : null;
            if (initial is not null)
                ShowCompactServiceNotice(initial, TimeSpan.FromSeconds(3.2));
            return;
        }

        CompactServiceNotice? notice =
            (airDropOn && !_lastAirDropOn) ? new("AirDrop : ON", BrandIconKind.AirDrop, "NotchAccent", true) :
            (quickShareOn && !_lastQuickShareOn) ? new("Nearby Share : ON", BrandIconKind.QuickShare, "NotchSuccess", true) :
            (airPlayOn && !_lastAirPlayOn) ? new("AirPlay : ON", BrandIconKind.AirPlay, "NotchAccent", true) :
            (castOn && !_lastChromecastOn) ? new("Chromecast : ON", BrandIconKind.Chromecast, "NotchSuccess", true) :
            (!airDropOn && _lastAirDropOn) ? new("AirDrop : OFF", BrandIconKind.AirDrop, "NotchTextMuted", false) :
            (!quickShareOn && _lastQuickShareOn) ? new("Nearby Share : OFF", BrandIconKind.QuickShare, "NotchTextMuted", false) :
            (!airPlayOn && _lastAirPlayOn) ? new("AirPlay : OFF", BrandIconKind.AirPlay, "NotchTextMuted", false) :
            (!castOn && _lastChromecastOn) ? new("Chromecast : OFF", BrandIconKind.Chromecast, "NotchTextMuted", false) :
            null;

        _lastAirDropOn = airDropOn;
        _lastQuickShareOn = quickShareOn;
        _lastAirPlayOn = airPlayOn;
        _lastChromecastOn = castOn;

        if (notice is not null)
            ShowCompactServiceNotice(notice, TimeSpan.FromSeconds(notice.IsTurnOn ? 3.2 : 2.2));
    }

    void ShowCompactServiceNotice(CompactServiceNotice notice, TimeSpan duration)
    {
        _compactServiceNotice = notice;
        ResetCompactIdle(restoreOpacity: !_fullscreenMuted);
        _serviceBannerTimer?.Stop();
        _serviceBannerTimer = new DispatcherTimer { Interval = duration };
        _serviceBannerTimer.Tick += (_, _) => FinishCompactServiceNotice();
        _serviceBannerTimer.Start();
        AnimateCompactTransition(notice.IsTurnOn);
    }

    void FinishCompactServiceNotice()
    {
        _serviceBannerTimer?.Stop();
        _serviceBannerTimer = null;
        SetCompactConnectingAnimation(false);
        var prev = _compactServiceNotice;
        if (prev is null) return;
        if (prev.IsConnecting && prev.IsBluetoothNotice && !string.Equals(prev.RetryDeviceName, "Bluetooth", StringComparison.OrdinalIgnoreCase))
        {
            ShowBluetoothRetryNotice(prev.RetryDeviceName ?? "Device", "Connection Failed · Offline");
            return;
        }
        _compactServiceNotice = null;
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        AnimateCompactTransition(isTurnOn: false);
        ReconcileMode(pulseOnChange: false);
        if (_retuckAfterBanner)
        {
            _retuckAfterBanner = false;
            if (!_userExpanded && !_tucked)
                TuckIsland();
        }
    }

    public void ExpireCompactServiceBannerForTest() => FinishCompactServiceNotice();

    void AnimateCompactTransition(bool isTurnOn)
    {
        if (_headless) return;
        PulseBounce(isTurnOn ? 1.054 : 1.028);
        Kick(isTurnOn ? 2.4 : 0.9);
        if (IslandShine is not null)
        {
            IslandShine.BeginAnimation(OpacityProperty, new DoubleAnimation(0, isTurnOn ? 0.56 : 0.22, TimeSpan.FromMilliseconds(220))
            {
                AutoReverse = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            });
        }
        if (CompactIdleLeft is not null)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            CompactIdleLeft.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
        }
        if (CompactLeftScale is not null)
        {
            var bounce = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };
            CompactLeftScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.90, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = bounce });
            CompactLeftScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.90, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = bounce });
        }
    }

    void AnimateNotificationPanel(FrameworkElement panel)
    {
        if (_headless) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        Kick(1.8);
        if (IslandShine is not null)
        {
            IslandShine.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.45, TimeSpan.FromMilliseconds(240))
            {
                AutoReverse = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            });
        }
    }

    (double Width, double Height) MeasureExpandedSize()
    {
        const double expandedWidth = 580;
        TabContentHost.InvalidateMeasure();
        PanelExpanded.InvalidateMeasure();
        PanelExpanded.UpdateLayout();
        PanelExpanded.Measure(new Size(expandedWidth, 640));
        double h = Math.Clamp(Math.Ceiling(PanelExpanded.DesiredSize.Height) + 3, 172, 640);
        return (expandedWidth, h);
    }

    void PulseBounce(double peak)
    {
        _scaleXSpring.Velocity += (peak - 1.0) * 14;
        _scaleYSpring.Velocity += (peak - 1.0) * 14;
        EnsureRendering();
    }

    void Squish(double scaleX, double scaleY)
    {
        if (_headless) return;
        _scaleXSpring.Target = scaleX;
        _scaleYSpring.Target = scaleY;
        EnsureRendering();
    }

    void Kick(double px)
    {
        if (_headless) return;
        _ripple = Math.Min(6.0, _ripple + px);
        EnsureRendering();
    }

    void ReleasePull()
    {
        _leadX.Target = 0;
        _leadY.Target = 0;
        _bodyX.Target = 0;
        _bodyY.Target = 0;
        _pullPointSet = false;
    }

    void FadeShine(double target, int ms)
    {
        if (_headless || IslandShine is null) return;
        IslandShine.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(ms)));
    }

    bool PullMoving => !(_leadX.IsSettled && _leadY.IsSettled && _bodyX.IsSettled && _bodyY.IsSettled);
    bool PullVisible => Math.Abs(_leadX.Value) + Math.Abs(_leadY.Value) + Math.Abs(_bodyX.Value) + Math.Abs(_bodyY.Value) > 0.2;

    void EnsureRendering()
    {
        if (_rendering) return;
        _rendering = true;
        _lastRenderTime = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRenderingFrame;
    }

    void OnRenderingFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastRenderTime) return;
        double dt = _lastRenderTime == TimeSpan.Zero
            ? 1.0 / 120.0
            : Math.Clamp((now - _lastRenderTime).TotalSeconds, 0.001, 1.0 / 24.0);
        _lastRenderTime = now;

        if (!_headless && _mode == IslandDisplayMode.Compact && !_tucked && !_draggingOver && !_fullscreenMuted && !_cursorYield.Yielding)
        {
            if (IslandNative.GetCursorPos(out var cur) && TryGetRestScreenBox(out var tl, out _, out double sx, out double sy))
                UpdateReach(cur, tl, sx, sy, dt);
        }

        _widthSpring.Step(dt);
        _heightSpring.Step(dt);
        _scaleXSpring.Step(dt);
        _scaleYSpring.Step(dt);
        _leadX.Step(dt);
        _leadY.Step(dt);
        _bodyX.Step(dt);
        _bodyY.Step(dt);

        _ripple *= Math.Exp(-dt * 2.4);
        if (_ripple < 0.03) _ripple = 0;
        _ripplePhase += dt * 7.8;

        double w = Math.Max(96, _widthSpring.Value);
        double h = Math.Max(26, _heightSpring.Value);
        Island.Width = w;
        Island.Height = h;
        ShadowHost.Width = w;
        ShadowHost.Height = h;
        IslandScale.ScaleX = _scaleXSpring.Value;
        IslandScale.ScaleY = _scaleYSpring.Value;
        IslandShift.X = _bodyX.Value;

        UpdateGeometry();

        if (_widthSpring.IsSettled && _heightSpring.IsSettled &&
            _scaleXSpring.IsSettled && _scaleYSpring.IsSettled &&
            !PullMoving && !PullVisible && !_approachHot && _ripple == 0)
        {
            _rendering = false;
            CompositionTarget.Rendering -= OnRenderingFrame;
        }
    }

    void UpdateGeometry()
    {
        double w = Math.Max(96, double.IsNaN(Island.Width) ? 136 : Island.Width);
        double h = Math.Max(26, double.IsNaN(Island.Height) ? 34 : Island.Height);
        double r = Math.Clamp(h * 0.36, 12, 22);
        bool pullActive = _mode == IslandDisplayMode.Compact && (PullVisible || _ripple > 0.05);
        var g = pullActive
            ? BuildFlowNotchGeometry(w, h, r, ear: 10, _pullPoint,
                new Vector(_leadX.Value - _bodyX.Value, _leadY.Value - _bodyY.Value), _ripple, _ripplePhase)
            : BuildNotchGeometry(w, h, r, ear: 10);
        g.Freeze();
        IslandShape.Data = g;
        IslandShadowPath.Data = g;
        if (IslandShine is not null) IslandShine.Data = g;
    }

    /// <summary>
    /// Atoll liquid FlowGeometry: pulls the rounded edge nearest the cursor into a smooth bell curve
    /// + optional hover ripple while keeping top-edge ears fused at y = 0.
    /// Adapted from FlowGeometry in dynamic-island-windows (MainWindow.Liquid.cs).
    /// </summary>
    static Geometry BuildFlowNotchGeometry(
        double w, double h, double r, double ear, Point lead, Vector pull, double ripple, double phase)
    {
        r = Math.Min(r, Math.Min(w / 2.2, h / 2.0));
        ear = Math.Min(ear, Math.Max(4, h - r));
        var pts = new List<Point>(180);
        double spread = 24 + h * 0.75;
        double perimeter = Math.Max(1, w + 2 * h);
        double arcLen = 0;

        void Add(double x, double y, double nx, double ny, double ds)
        {
            arcLen += ds;
            double dx = lead.X - x;
            double dy = lead.Y - y;
            double d2 = (dx * dx + dy * dy) / (spread * spread);
            double amount = 1.0 / (1.0 + d2 * (1.0 + 0.6 * d2));
            double anchor = Math.Pow(Math.Clamp(y / h, 0, 1), 1.15);
            amount *= anchor;
            double wave = ripple > 0
                ? ripple * anchor * Math.Sin(2 * Math.PI * 3 * arcLen / perimeter - phase)
                : 0;
            pts.Add(new Point(x + pull.X * amount + nx * wave, y + pull.Y * amount + ny * wave));
        }

        void Arc(double cx, double cy, double fromDeg, double toDeg)
        {
            int n = Math.Max(6, (int)(r * Math.PI / 2 / 2.2));
            double ds = (r * Math.PI / 2) / n;
            for (int i = 1; i <= n; i++)
            {
                double a = (fromDeg + (toDeg - fromDeg) * i / n) * Math.PI / 180.0;
                double nx = Math.Cos(a), ny = Math.Sin(a);
                Add(cx + r * nx, cy + r * ny, nx, ny, ds);
            }
        }

        const double step = 2.0;
        pts.Add(new Point(-ear, 0));
        for (int i = 1; i <= 6; i++)
        {
            double t = i / 6.0;
            pts.Add(new Point(-ear + ear * (1 - (1 - t) * (1 - t)), ear * t * t));
        }
        for (double y = ear + step; y < h - r; y += step) Add(0, y, -1, 0, step);
        Arc(r, h - r, 180, 90);
        for (double x = r + step; x < w - r; x += step) Add(x, h, 0, 1, step);
        Arc(w - r, h - r, 90, 0);
        for (double y = h - r - step; y > ear; y -= step) Add(w, y, 1, 0, step);
        for (int i = 0; i <= 6; i++)
        {
            double t = i / 6.0;
            pts.Add(new Point(w + ear * t * t, ear * (1 - t) * (1 - t)));
        }

        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], true, true);
            c.PolyLineTo(pts.GetRange(1, pts.Count - 1), true, true);
        }
        return g;
    }

    /// <summary>
    /// Top-docked hardware notch geometry with concave top-edge fillets ("ears") and clean bottom arcs.
    /// Adapted from DockedGeometry in dynamic-island-windows (MainWindow.Liquid.cs).
    /// </summary>
    public static Geometry BuildNotchGeometry(double w, double h, double r, double ear = 10)
    {
        r = Math.Min(r, Math.Min(w / 2.2, h / 2.0));
        ear = Math.Min(ear, Math.Max(4, h - r));
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(-ear, 0), true, true);
            c.QuadraticBezierTo(new Point(0, 0), new Point(0, ear), true, true);
            c.LineTo(new Point(0, h - r), true, true);
            c.ArcTo(new Point(r, h), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, true);
            c.LineTo(new Point(w - r, h), true, true);
            c.ArcTo(new Point(w, h - r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, true);
            c.LineTo(new Point(w, ear), true, true);
            c.QuadraticBezierTo(new Point(w, 0), new Point(w + ear, 0), true, true);
        }
        return g;
    }

    bool TryGetRestScreenBox(out Point tl, out Rect solidRect, out double sx, out double sy)
    {
        tl = default;
        solidRect = default;
        sx = 1.0;
        sy = 1.0;
        if (_headless || PresentationSource.FromVisual(Root) is null) return false;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            double w = Island.ActualWidth > 10 ? Island.ActualWidth : _widthSpring.Value;
            double h = Island.ActualHeight > 10 ? Island.ActualHeight : _heightSpring.Value;
            double rootW = Root.ActualWidth > 10 ? Root.ActualWidth : Width;
            double leftDip = Math.Max(0, (rootW - w) / 2.0);
            tl = Root.PointToScreen(new Point(leftDip, 0));
            solidRect = new Rect(tl.X, tl.Y, w * sx, h * sy);
            return true;
        }
        catch
        {
            return false;
        }
    }

    bool TryGetHandleScreenRect(out Rect handleRect)
    {
        handleRect = default;
        if (_headless || PresentationSource.FromVisual(Handle) is null || Handle.Visibility != Visibility.Visible)
            return false;
        try
        {
            var tl = Handle.PointToScreen(new Point(0, 0));
            var br = Handle.PointToScreen(new Point(Math.Max(Handle.ActualWidth, 88), Math.Max(Handle.ActualHeight, 12)));
            handleRect = new Rect(tl, br);
            return true;
        }
        catch
        {
            return false;
        }
    }

    void TickCursorAndFullscreen()
    {
        UpdateLiveClock();
        if (_headless || !IsVisible) return;

        IslandNative.GetCursorPos(out var cursor);
        var p = new Point(cursor.X, cursor.Y);

        if (_tucked)
        {
            _approachHot = false;
            if (_handleDragTracking)
            {
                if ((IslandNative.GetAsyncKeyState(0x01) & 0x8000) == 0)
                {
                    _handleDragTracking = false;
                }
                else if (TryHandleHiddenDrag(cursor.Y))
                {
                    return;
                }
            }
            bool onHandle = TryGetHandleScreenRect(out var handleRect) && handleRect.Contains(p);
            IslandNative.SetClickThrough(_hwnd, !onHandle && !_handleDragTracking);
            return;
        }

        if (_waitDragRelease && (IslandNative.GetAsyncKeyState(0x01) & 0x8000) == 0)
        {
            _waitDragRelease = false;
            _suppressNextClick = false;
        }

        if (_dragTracking)
        {
            if ((IslandNative.GetAsyncKeyState(0x01) & 0x8000) == 0)
            {
                _dragTracking = false;
            }
            else if (TryHandleDragGesture(cursor.Y))
            {
                return;
            }
        }

        bool urgent = _mode is IslandDisplayMode.IncomingOffer or IslandDisplayMode.DropTarget;
        bool fs = IslandNative.IsFullscreenAppActive(_hwnd);
        if (fs && !urgent && !_userExpanded)
        {
            if (!_fullscreenMuted)
            {
                _fullscreenMuted = true;
                FadeIsland(0.0, 180);
            }
            IslandNative.SetClickThrough(_hwnd, true);
            return;
        }
        else if (_fullscreenMuted)
        {
            _fullscreenMuted = false;
            ResetCompactIdle(restoreOpacity: false);
            FadeIsland(1.0, 200);
        }

        bool hasBox = TryGetRestScreenBox(out var tl, out var solidRect, out double sxW, out double syW);
        bool onSolidIsland = hasBox && solidRect.Contains(p);

        if (_mode == IslandDisplayMode.Expanded && _userExpanded && !_draggingOver)
        {
            bool mouseOutsideClick = !onSolidIsland && !_waitDragRelease &&
                (((IslandNative.GetAsyncKeyState(0x01) & 0x8000) != 0) ||
                 ((IslandNative.GetAsyncKeyState(0x02) & 0x8000) != 0));
            IntPtr fgNow = IslandNative.GetForegroundWindow();
            bool fgSwitched = !onSolidIsland && fgNow != IntPtr.Zero && fgNow != _hwnd && _expandFgHwnd != IntPtr.Zero && fgNow != _expandFgHwnd;
            if (mouseOutsideClick || fgSwitched)
            {
                _hoverCollapseTimer?.Stop();
                _userExpanded = false;
                _expandFgHwnd = IntPtr.Zero;
                ExitInputFocus();
                ReconcileMode(pulseOnChange: false);
                IslandNative.SetClickThrough(_hwnd, true);
                return;
            }
            if (!onSolidIsland && !_editingInput && !_waitDragRelease && _hoverCollapseTimer is not { IsEnabled: true })
            {
                _hoverCollapseTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
                _hoverCollapseTimer.Tick -= OnHoverCollapseTick;
                _hoverCollapseTimer.Tick += OnHoverCollapseTick;
                _hoverCollapseTimer.Start();
            }
        }

        if (_mode != IslandDisplayMode.Compact || _draggingOver || _editingInput)
        {
            _approachHot = false;
            if (_cursorYield.Reset()) WakeFromYield();
            if (PullMoving || PullVisible) { ReleasePull(); EnsureRendering(); }
            IslandNative.SetClickThrough(_hwnd, !_draggingOver && !onSolidIsland && !_waitDragRelease);
            return;
        }

        if (!hasBox) return;

        bool insideYield = onSolidIsland;
        var scr = Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y));
        bool atTop = insideYield && p.Y <= scr.Bounds.Top + 1;
        bool windowUnder = insideYield && HasForeignWindowUnder(solidRect);

        int delta = _cursorYield.Step(_clock.ElapsedMilliseconds, p, insideYield, atTop, windowUnder, fs);
        if (delta > 0)
        {
            _approachHot = false;
            ReleasePull();
            Squish(1.0, 1.0);
            FadeShine(0, 120);
            IslandNative.SetClickThrough(_hwnd, true);
            FadeIsland(0.14, 150);
            return;
        }
        else if (delta < 0)
        {
            WakeFromYield();
            if (insideYield)
                ApplyCompactHoverVisuals(true);
        }

        if (_cursorYield.Yielding)
        {
            IslandNative.SetClickThrough(_hwnd, true);
            return;
        }

        if (onSolidIsland)
            ResetCompactIdle();
        else
            EvaluateCompactIdle(_clock.ElapsedMilliseconds);

        // Strict click-through outside the real solid Island rect so drop shadows and
        // hover-approach animations never block clicks or scrolling underneath.
        IslandNative.SetClickThrough(_hwnd, !onSolidIsland);

        double wDip = Island.ActualWidth > 10 ? Island.ActualWidth : _widthSpring.Value;
        double hDip = Island.ActualHeight > 10 ? Island.ActualHeight : _heightSpring.Value;
        double lx = (cursor.X - tl.X) / sxW;
        double ly = (cursor.Y - tl.Y) / syW;
        double dx = lx < 0 ? lx : lx > wDip ? lx - wDip : 0;
        double dy = ly > hDip ? ly - hDip : ly < 0 ? ly : 0;
        bool hot = Math.Sqrt(dx * dx + dy * dy) < 195;
        _approachHot = hot;
        if (hot)
        {
            EnsureRendering();
        }
        else if (PullMoving || PullVisible)
        {
            ReleasePull();
            EnsureRendering();
        }
    }

    void UpdateReach(IslandNative.POINT cursor, Point tl, double sx, double sy, double dt)
    {
        double vx = 0, vy = 0;
        double x = (cursor.X - tl.X) / sx;
        double y = (cursor.Y - tl.Y) / sy;
        double w = Island.ActualWidth;
        double h = Island.ActualHeight;
        double r = Math.Clamp(h * 0.36, 12, 22);
        double dx = x < 0 ? x : x > w ? x - w : 0;
        double dy = y > h ? y - h : y < 0 ? y : 0;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        const double range = 175;
        if (dist > 0 && dist < range && w > 10 && h > 10)
        {
            double k = 1 - dist / range;
            k = k * k * (3 - 2 * k);
            double cx = Math.Clamp(x, r, Math.Max(r, w - r));
            double cy = Math.Clamp(y, r, Math.Max(r, h - r));
            double ox = x - cx, oy = y - cy, ol = Math.Sqrt(ox * ox + oy * oy);
            if (ol > 0.001)
            {
                var near = new Point(cx + ox / ol * r, cy + oy / ol * r);
                double alpha = 1.0 - Math.Exp(-dt * 24.0);
                _pullPoint = _pullPointSet
                    ? new Point(_pullPoint.X + (near.X - _pullPoint.X) * alpha, _pullPoint.Y + (near.Y - _pullPoint.Y) * alpha)
                    : near;
                _pullPointSet = true;
                double gap = Math.Max(0, ol - r);
                double pull = Math.Min(15.0 * k, gap * 0.65);
                vx = ox / ol * pull;
                vy = oy / ol * pull;
            }
        }
        // Top-docked notch keeps its base centered while the liquid contour reaches smoothly
        // toward the cursor; clicks outside the rest box still pass through via WS_EX_TRANSPARENT.
        _leadX.Target = vx;
        _leadY.Target = vy;
        _bodyX.Target = 0;
        _bodyY.Target = 0;
    }

    void WakeFromYield()
    {
        bool onSolid = TryGetRestScreenBox(out _, out var solidRect, out _, out _) &&
                       IslandNative.GetCursorPos(out var c) &&
                       solidRect.Contains(new Point(c.X, c.Y));
        IslandNative.SetClickThrough(_hwnd, !onSolid && !_draggingOver);
        if (!_fullscreenMuted) FadeIsland(_idleFaded ? CompactIdleOpacity : 1.0, 160);
    }

    void ResetCompactIdle(bool restoreOpacity = true)
    {
        _compactIdleSinceMs = _clock.ElapsedMilliseconds;
        if (!_idleFaded) return;
        _idleFaded = false;
        if (restoreOpacity && !_tucked && !_fullscreenMuted && !_cursorYield.Yielding)
            FadeIsland(1.0, 180);
    }

    void EvaluateCompactIdle(long nowMs)
    {
        if (_tucked || _mode != IslandDisplayMode.Compact || _draggingOver || _editingInput || _userExpanded) return;
        if (_fullscreenMuted || _cursorYield.Yielding) return;

        long idleMs = Math.Max(0, nowMs - _compactIdleSinceMs);
        if (_autoHideWhenIdle && idleMs >= CompactIdleAutoHideMs)
        {
            _idleFaded = false;
            TuckIsland();
            return;
        }
        if (idleMs >= CompactIdleFadeMs && !_idleFaded)
        {
            _idleFaded = true;
            FadeIsland(CompactIdleOpacity, 360);
        }
    }

    public void EvaluateCompactIdleForTest(long idleElapsedMs) =>
        EvaluateCompactIdle(_compactIdleSinceMs + Math.Max(0, idleElapsedMs));

    void ApplyCompactHoverVisuals(bool hovered)
    {
        if (hovered && _mode == IslandDisplayMode.Compact && !_draggingOver)
        {
            if (!_compactHovered)
            {
                _compactHovered = true;
                Kick(1.1);
            }
            Squish(1.045, 1.055);
            FadeShine(0.55, 150);
        }
        else
        {
            _compactHovered = false;
            Squish(1.0, 1.0);
            FadeShine(0, 180);
        }
    }

    bool HasForeignWindowUnder(Rect rect)
    {
        var fg = IslandNative.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd || IslandNative.IsIconic(fg)) return false;
        if (IslandNative.ClassName(fg) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;
        if (!IslandNative.GetWindowRect(fg, out var r)) return false;
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top).IntersectsWith(rect);
    }

    void FadeIsland(double target, int ms)
    {
        if (_headless)
        {
            Island.BeginAnimation(OpacityProperty, null);
            Island.Opacity = target;
            return;
        }
        Island.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(ms)));
    }

    bool CursorOnIsland()
    {
        if (_headless || PresentationSource.FromVisual(Island) is null) return Island.IsMouseOver;
        if (!IslandNative.GetCursorPos(out var p)) return Island.IsMouseOver;
        try
        {
            var at = Island.PointFromScreen(new Point(p.X, p.Y));
            return at.X >= -2 && at.Y >= -2 && at.X <= Island.ActualWidth + 2 && at.Y <= Island.ActualHeight + 2;
        }
        catch
        {
            return Island.IsMouseOver;
        }
    }

    void Island_MouseEnter(object sender, MouseEventArgs e)
    {
        _hoverCollapseTimer?.Stop();
        if (_cursorYield.Yielding) return;
        ResetCompactIdle();
        ApplyCompactHoverVisuals(true);
    }

    void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        ReleasePull();
        ApplyCompactHoverVisuals(false);
        if (!_userExpanded || _editingInput || CursorOnIsland()) return;
        _hoverCollapseTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
        _hoverCollapseTimer.Tick -= OnHoverCollapseTick;
        _hoverCollapseTimer.Tick += OnHoverCollapseTick;
        _hoverCollapseTimer.Start();
    }

    void Island_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ResetCompactIdle();
        if (e.OriginalSource is DependencyObject d &&
            (FindAncestor<ButtonBase>(d) is not null ||
             FindAncestor<TextBoxBase>(d) is not null ||
             FindAncestor<PasswordBox>(d) is not null))
            return;
        _dragTracking = true;
        _suppressNextClick = false;
        _dragStartScreenY = IslandNative.GetCursorPos(out var cur) ? cur.Y : (int)Math.Round(e.GetPosition(this).Y);
    }

    bool TryHandleDragGesture(int currentScreenY)
    {
        int dy = currentScreenY - _dragStartScreenY;
        if (dy <= -14)
        {
            _dragTracking = false;
            _suppressNextClick = true;
            if (_mode == IslandDisplayMode.PhoneCall)
            {
                _callMinimizedToCompact = true;
                _userExpanded = false;
                ReconcileMode(pulseOnChange: true);
                return true;
            }
            TuckIsland();
            return true;
        }
        if ((_mode == IslandDisplayMode.Compact || _mode == IslandDisplayMode.PhoneCall) && dy >= 12)
        {
            _dragTracking = false;
            _suppressNextClick = true;
            _waitDragRelease = true;
            ExpandHub();
            return true;
        }
        return false;
    }

    void Island_MouseMove(object sender, MouseEventArgs e)
    {
        if (_headless || _tucked || _draggingOver) return;
        if (_dragTracking && e.LeftButton == MouseButtonState.Pressed &&
            IslandNative.GetCursorPos(out var cur))
        {
            TryHandleDragGesture(cur.Y);
        }
    }

    void OnHoverCollapseTick(object? sender, EventArgs e)
    {
        _hoverCollapseTimer?.Stop();
        if (!CursorOnIsland() && !_editingInput)
        {
            _userExpanded = false;
            ExitInputFocus();
            ReconcileMode(pulseOnChange: false);
        }
    }

    void Island_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool suppress = _suppressNextClick;
        _dragTracking = false;
        _waitDragRelease = false;
        _suppressNextClick = false;
        if (suppress) return;

        if (e.OriginalSource is DependencyObject d &&
            (FindAncestor<ButtonBase>(d) is not null ||
             FindAncestor<TextBoxBase>(d) is not null ||
             FindAncestor<PasswordBox>(d) is not null))
            return;
        if (_mode == IslandDisplayMode.PhoneCall)
        {
            ExpandHub();
            return;
        }
        if (_mode == IslandDisplayMode.Compact)
        {
            if (_compactServiceNotice is not null && _pendingNotchBannerItem is { } pendingNotif)
            {
                _compactServiceNotice = null;
                _serviceBannerTimer?.Stop();
                _pendingNotchBannerItem = null;
                DismissExpandedBluetoothNotifBanner();
                OpenBluetoothDetail(pendingNotif, expandToBtTab: true);
                return;
            }
            if (_compactServiceNotice is { IsBluetoothNotice: true })
            {
                ExpandHub(IslandHubTab.Bluetooth);
                return;
            }
            _userExpanded = true;
            if (!_headless) _expandFgHwnd = IslandNative.GetForegroundWindow();
            ReconcileMode(pulseOnChange: true);
            _callbacks.OnHubOpened?.Invoke();
        }
        else if (_mode == IslandDisplayMode.ClipboardNotice)
        {
            _clipboardNotice = null;
            ExpandHub(IslandHubTab.Clipboard);
        }
        else if (_mode == IslandDisplayMode.DeviceFoundToast)
        {
            _userExpanded = true;
            if (!_headless) _expandFgHwnd = IslandNative.GetForegroundWindow();
            ReconcileMode(pulseOnChange: true);
            _callbacks.OnHubOpened?.Invoke();
        }
    }

    static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    void Island_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        _draggingOver = true;
        var peers = _snapshot?.Peers ?? [];
        DropTargetPrompt.Text = peers.Count == 1
            ? $"Release to send to {peers[0].Name} ({peers[0].DeviceKindLabel})"
            : peers.Count > 1
                ? "Release files to pick an Apple or Android device"
                : "Release files to stage in AiroNotch";
        ReconcileMode(pulseOnChange: true);
    }

    void Island_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Island_DragLeave(object sender, DragEventArgs e)
    {
        if (!_draggingOver) return;
        _draggingOver = false;
        ReconcileMode(pulseOnChange: false);
    }

    void Island_Drop(object sender, DragEventArgs e)
    {
        _draggingOver = false;
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            PulseBounce(1.06);
            _callbacks.DropFilesToIsland?.Invoke(files);
        }
        ReconcileMode(pulseOnChange: false);
    }

    string FormatClockNow() => _clockUse24Hour
        ? DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
        : DateTime.Now.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

    void UpdateLiveClock()
    {
        string nowTime = FormatClockNow();
        if (_expandedShowingTime && ExpandedClockText is not null && ExpandedClockText.Text != nowTime)
            ExpandedClockText.Text = nowTime;
        if (_compactShowingTime && CompactRightText is not null && CompactRightText.Text != nowTime)
        {
            CompactRightText.Text = nowTime;
            if (_mode == IslandDisplayMode.PhoneCall)
        {
            ExpandHub();
            return;
        }
        if (_mode == IslandDisplayMode.Compact)
                ReconcileMode(pulseOnChange: false);
        }
    }

    void HubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingTabUi) return;
        var tab = sender == HubTabWifi ? IslandHubTab.Wifi
            : sender == HubTabBluetooth ? IslandHubTab.Bluetooth
            : sender == HubTabClipboard ? IslandHubTab.Clipboard
            : sender == HubTabMedia ? IslandHubTab.Media
            : sender == HubTabMirror ? IslandHubTab.Mirror
            : sender == HubTabTools ? IslandHubTab.Tools
            : IslandHubTab.Drop;
        SelectHubTab(tab);
        if (tab == IslandHubTab.Bluetooth)
        {
            if (BtSubMessagesBtn.IsChecked == true) _callbacks.AcknowledgeUnreadMessages?.Invoke();
            if (BtSubRecentsBtn.IsChecked == true) TriggerAcknowledgeMissedCalls();
        }
        SetRadarPulseAnimation(tab == IslandHubTab.Drop && _snapshot?.Peers.Count == 0 && _userExpanded);
        PulseBounce(1.02);
    }

    void CycleTheme_Click(object sender, RoutedEventArgs e)
    {
        var next = IslandThemes.Next(_activeThemeId);
        ApplyIslandTheme(next.Id);
        PulseBounce(1.04);
        _callbacks.SelectIslandTheme?.Invoke(next.Id);
    }

    void ScanNearby_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.IsActiveServiceEnabled == false) return;
        SetNearbyScanAnimation(true);
        _nearbyScanTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _nearbyScanTimer.Tick -= OnNearbyScanTimerTick;
        _nearbyScanTimer.Tick += OnNearbyScanTimerTick;
        _nearbyScanTimer.Stop();
        _nearbyScanTimer.Start();
        PulseBounce(1.04);
        _callbacks.ScanNearby?.Invoke();
    }

    void IslandMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingModeUi) return;
        var target = sender == IslandAndroidBtn ? "quickshare" : "airdrop";
        PulseBounce(1.03);
        _callbacks.SwitchNearbyService?.Invoke(target);
    }

    void OpenNearbyToast_Click(object sender, RoutedEventArgs e)
    {
        _toastTimer?.Stop();
        ExpandHub(IslandHubTab.Drop);
    }

    void QuitApp_Click(object sender, RoutedEventArgs e)
    {
        _userExpanded = false;
        ExitInputFocus();
        _callbacks.QuitAppRequested?.Invoke();
    }

    void HideIsland_Click(object sender, RoutedEventArgs e) => TuckIsland();

    void CollapseToCompact_Click(object sender, RoutedEventArgs e)
    {
        _userExpanded = false;
        _expandFgHwnd = IntPtr.Zero;
        ExitInputFocus();
        ReconcileMode(pulseOnChange: false);
    }

    public void TuckIsland()
    {
        _retuckAfterBanner = false;
        if (_tucked) return;
        _tucked = true;
        _idleFaded = false;
        _handleDragTracking = false;
        _suppressNextHandleClick = false;
        _tuckCooldownUntilUtc = DateTime.UtcNow.AddMilliseconds(600);
        _userExpanded = false;
        _approachHot = false;
        ReleasePull();
        ExitInputFocus();
        _clipboardNotice = null;
        _clipboardTimer?.Stop();
        _toastTimer?.Stop();
        _hoverCollapseTimer?.Stop();

        if (_headless)
        {
            FadeIsland(0, 0);
            Island.Visibility = Visibility.Collapsed;
            ShadowHost.Visibility = Visibility.Collapsed;
            Handle.Visibility = Visibility.Visible;
            return;
        }

        IslandNative.SetClickThrough(_hwnd, true);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var slideUp = new DoubleAnimation(0, -40, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fadeOut.Completed += (_, _) =>
        {
            if (!_tucked) return;
            Island.Visibility = Visibility.Collapsed;
            ShadowHost.Visibility = Visibility.Collapsed;
            Handle.Visibility = Visibility.Visible;
            Handle.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        };
        IslandShift.BeginAnimation(TranslateTransform.YProperty, slideUp);
        Island.BeginAnimation(OpacityProperty, fadeOut);
    }

    public void UntuckIsland(bool expandHub)
    {
        if (expandHub) _retuckAfterBanner = false;
        if (!_tucked) return;
        _tucked = false;
        _idleFaded = false;
        _compactIdleSinceMs = _clock.ElapsedMilliseconds;
        Handle.Visibility = Visibility.Collapsed;
        Island.Visibility = Visibility.Visible;
        ShadowHost.Visibility = Visibility.Visible;
        if (_headless) FadeIsland(1.0, 0);
        _userExpanded = expandHub;
        if (expandHub && !_headless) _expandFgHwnd = IslandNative.GetForegroundWindow();
        ReconcileMode(pulseOnChange: true);

        if (!_headless)
        {
            WakeFromYield();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            IslandShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-34, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            Island.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        }
        if (expandHub) _callbacks.OnHubOpened?.Invoke();
    }

    void Handle_MouseEnter(object sender, MouseEventArgs e) => AnimateHandleHover(true);

    void Handle_MouseLeave(object sender, MouseEventArgs e) => AnimateHandleHover(false);

    void AnimateHandleHover(bool hovered)
    {
        if (_handleHovered == hovered) return;
        _handleHovered = hovered;
        var ease = new CubicEase { EasingMode = hovered ? EasingMode.EaseOut : EasingMode.EaseInOut };
        var dur = TimeSpan.FromMilliseconds(hovered ? 180 : 200);
        if (_headless)
        {
            HandlePill.Width = hovered ? 92 : 58;
            HandlePill.Height = hovered ? 7 : 5;
            return;
        }
        HandlePill.BeginAnimation(WidthProperty, new DoubleAnimation(hovered ? 92 : 58, dur) { EasingFunction = ease });
        HandlePill.BeginAnimation(HeightProperty, new DoubleAnimation(hovered ? 7 : 5, dur) { EasingFunction = ease });
        HandleShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(hovered ? 2.5 : 0, dur) { EasingFunction = ease });
        HandleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hovered ? 1.06 : 1.0, dur) { EasingFunction = ease });
        HandleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hovered ? 1.15 : 1.0, dur) { EasingFunction = ease });
        if (hovered && TryFindResource("NotchAccent") is Brush accent)
        {
            HandlePill.BorderBrush = accent;
            HandlePill.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = accent is SolidColorBrush scb ? scb.Color : Color.FromRgb(10, 132, 255),
                BlurRadius = 10,
                ShadowDepth = 0,
                Opacity = 0.72,
            };
        }
        else if (TryFindResource("NotchBorder") is Brush idleBorder)
        {
            HandlePill.BorderBrush = idleBorder;
            HandlePill.Effect = null;
        }
    }

    bool TryHandleHiddenDrag(int currentScreenY)
    {
        if (!_tucked || !_handleDragTracking || currentScreenY - _handleDragStartScreenY < 10)
            return false;
        _handleDragTracking = false;
        _suppressNextHandleClick = true;
        _suppressNextClick = true;
        _waitDragRelease = true;
        AnimateHandleHover(false);
        UntuckIsland(expandHub: false);
        return true;
    }

    void Handle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_tucked) return;
        _handleDragTracking = true;
        _suppressNextHandleClick = false;
        _handleDragStartScreenY = IslandNative.GetCursorPos(out var cur) ? cur.Y : (int)Math.Round(e.GetPosition(this).Y);
    }

    void Handle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_headless || !_tucked || !_handleDragTracking || e.LeftButton != MouseButtonState.Pressed) return;
        if (IslandNative.GetCursorPos(out var cur))
            TryHandleHiddenDrag(cur.Y);
    }

    void Handle_Click(object sender, MouseButtonEventArgs e)
    {
        bool suppress = _suppressNextHandleClick;
        _handleDragTracking = false;
        _suppressNextHandleClick = false;
        if (suppress || !_tucked) return;
        AnimateHandleHover(false);
        UntuckIsland(expandHub: false);
    }

    void NearbyPower_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleActiveServicePower?.Invoke(NearbyPowerToggle.IsChecked == true);
        PulseBounce(1.03);
    }

    void OpenAirPlay_Click(object sender, RoutedEventArgs e)
    {
        _userExpanded = false;
        ExitInputFocus();
        ReconcileMode(pulseOnChange: false);
        _callbacks.OpenAirPlayWindow?.Invoke();
    }

    void StopAirPlay_Click(object sender, RoutedEventArgs e)
    {
        _callbacks.StopAirPlaySession?.Invoke();
        PulseBounce(1.03);
    }

    void ToggleAirPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleAirPlayEnabled?.Invoke(IslandAirPlayToggle.IsChecked == true);
        PulseBounce(1.02);
    }

    void ToggleChromecast_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleChromecastEnabled?.Invoke(IslandChromecastToggle.IsChecked == true);
        PulseBounce(1.03);
    }

    void OpenCast_Click(object sender, RoutedEventArgs e)
    {
        _userExpanded = false;
        ExitInputFocus();
        ReconcileMode(pulseOnChange: false);
        _callbacks.OpenCastWindow?.Invoke();
    }

    void StopCast_Click(object sender, RoutedEventArgs e)
    {
        _callbacks.StopCastSession?.Invoke();
        PulseBounce(1.03);
    }

    void DismissCapability_Click(object sender, RoutedEventArgs e)
    {
        _callbacks.DismissCapabilityBanner?.Invoke();
        PulseBounce(1.02);
    }

    void DismissSwitchWarning_Click(object sender, RoutedEventArgs e)
    {
        _callbacks.DismissSwitchWarning?.Invoke();
        PulseBounce(1.02);
    }

    void HubTabTools_Click(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingTabUi) return;
        if (_activeTab == IslandHubTab.About)
        {
            SelectHubTab(IslandHubTab.Tools);
            PulseBounce(1.02);
        }
    }

    void AboutTab_Click(object sender, RoutedEventArgs e)
    {
        SelectHubTab(IslandHubTab.About);
        PulseBounce(1.03);
    }

    void AboutBack_Click(object sender, RoutedEventArgs e)
    {
        SelectHubTab(IslandHubTab.Tools);
        PulseBounce(1.02);
    }

    void OpenUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && !string.IsNullOrWhiteSpace(url))
            _callbacks.OpenUrl?.Invoke(url);
        PulseBounce(1.03);
    }

    void HardwareCheck_Click(object sender, RoutedEventArgs e)
    {
        _callbacks.RunHardwareCheck?.Invoke();
        SelectHubTab(IslandHubTab.Drop);
        PulseBounce(1.03);
    }

    void MediaPrev_Click(object sender, RoutedEventArgs e) { e.Handled = true; PulseBounce(1.02); _callbacks.SendMediaCommand?.Invoke("prev"); }
    void MediaPlayPause_Click(object sender, RoutedEventArgs e) { e.Handled = true; PulseBounce(1.03); _callbacks.SendMediaCommand?.Invoke("playpause"); }
    void MediaNext_Click(object sender, RoutedEventArgs e) { e.Handled = true; PulseBounce(1.02); _callbacks.SendMediaCommand?.Invoke("next"); }
    void VolDown_Click(object sender, RoutedEventArgs e) { e.Handled = true; PulseBounce(1.02); _callbacks.SendMediaCommand?.Invoke("voldown"); }
    void VolMute_Click(object sender, RoutedEventArgs e) { e.Handled = true; PulseBounce(1.02); _callbacks.SendMediaCommand?.Invoke("mute"); }
    void VolUp_Click(object sender, RoutedEventArgs e) { e.Handled = true; PulseBounce(1.02); _callbacks.SendMediaCommand?.Invoke("volup"); }

    void MediaSrc_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingMediaSrc) return;
        var src = sender == MediaSrcPcBtn ? "pc" : (sender == MediaSrcPhoneBtn ? "phone" : "auto");
        PulseBounce(1.02);
        _callbacks.SelectMediaSource?.Invoke(src);
    }

    void MediaPhoneAudio_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        bool currentlyStreaming = _snapshot?.ActiveMedia?.IsStreamingAudioToPc ?? false;
        _callbacks.TogglePhoneAudioToPc?.Invoke(!currentlyStreaming);
    }

    void IslandClockFmt_Click(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingToolsUi) return;
        bool use24 = sender == IslandClock24Btn;
        _clockUse24Hour = use24;
        UpdateLiveClock();
        _callbacks.ToggleClockFormat?.Invoke(use24);
        PulseBounce(1.02);
    }

    void IslandAutoHide_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        bool enabled = IslandAutoHideToggle.IsChecked == true;
        _autoHideWhenIdle = enabled;
        _callbacks.ToggleIslandAutoHide?.Invoke(enabled);
        PulseBounce(1.02);
    }

    void IslandAutoRepair_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleAutoRepairNetwork?.Invoke(IslandAutoRepairToggle.IsChecked == true);
        PulseBounce(1.02);
    }

    void IslandStartup_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleStartOnStartup?.Invoke(IslandStartupToggle.IsChecked == true);
        PulseBounce(1.02);
    }

    void IslandCallTune_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        SetIncomingCallTuneEnabled(IslandCallTuneToggle.IsChecked == true);
        PulseBounce(1.02);
    }

    void BeginSwitchLoadingGuard(bool isBt, bool targetOn)
    {
        if (isBt)
        {
            _btSwitchPendingTarget = targetOn;
            _btSwitchPendingSinceMs = _clock.ElapsedMilliseconds;
            if (BtMasterSwitch is not null) BtMasterSwitch.Tag = "Loading";
            if (IslandBluetoothToggle is not null) IslandBluetoothToggle.Tag = "Loading";
        }
        else
        {
            _wifiSwitchPendingTarget = targetOn;
            _wifiSwitchPendingSinceMs = _clock.ElapsedMilliseconds;
            if (WifiMasterSwitch is not null) WifiMasterSwitch.Tag = "Loading";
        }
    }

    void IslandBluetooth_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        bool on = IslandBluetoothToggle.IsChecked == true;
        _syncingToolsUi = true;
        try
        {
            if (BtMasterSwitch is not null) BtMasterSwitch.IsChecked = on;
        }
        finally { _syncingToolsUi = false; }
        BeginSwitchLoadingGuard(isBt: true, on);
        _callbacks.ToggleBluetoothEnabled?.Invoke(on);
        PulseBounce(1.02);
    }

    void BtMasterSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        bool on = BtMasterSwitch.IsChecked == true;
        _syncingToolsUi = true;
        try { if (IslandBluetoothToggle is not null) IslandBluetoothToggle.IsChecked = on; }
        finally { _syncingToolsUi = false; }
        BeginSwitchLoadingGuard(isBt: true, on);
        _callbacks.ToggleBluetoothEnabled?.Invoke(on);
        PulseBounce(1.02);
    }

    void BtTurnOnSystem_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseBounce(1.03);
        ShowBluetoothConnecting("Bluetooth");
        _callbacks.TurnOnSystemBluetooth?.Invoke();
    }

    void CallTuneToggle_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        SetIncomingCallTuneEnabled(!_incomingCallTuneEnabled);
        PulseBounce(1.02);
    }

    void SetIncomingCallTuneEnabled(bool enabled)
    {
        _incomingCallTuneEnabled = enabled;
        UpdateCallTuneButtons();
        UpdateCallUi(_snapshot?.ActiveCall);
        _callbacks.ToggleIncomingCallTune?.Invoke(enabled);
    }

    void UpdateCallTuneButtons()
    {
        string glyph = _incomingCallTuneEnabled ? "\uEA8F" : "\uE7ED";
        string tip = _incomingCallTuneEnabled ? "Ring" : "Silent";
        // Ring = Blue, Silent = Red
        string fgKey = _incomingCallTuneEnabled ? "NotchAccent" : "NotchDanger";
        string bgKey = _incomingCallTuneEnabled ? "NotchAccentSubtle" : "NotchDangerSubtle";

        void StyleRingBtn(Button? btn, TextBlock? glyphTxt)
        {
            if (glyphTxt is not null)
            {
                glyphTxt.Text = glyph;
                glyphTxt.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            }
            if (btn is not null)
            {
                btn.ToolTip = tip;
                btn.SetResourceReference(Button.BackgroundProperty, bgKey);
                btn.SetResourceReference(Button.BorderBrushProperty, fgKey);
                btn.BorderThickness = new Thickness(1);
            }
        }

        StyleRingBtn(CallTuneBtn, CallTuneGlyph);
        StyleRingBtn(BtCallTuneBtn, BtCallTuneGlyph);
    }

    void IslandPluginInstall_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.InstallPlugin?.Invoke();
    }

    void UpdateCallUi(IslandCallItem? call)
    {
        if (call is null)
        {
            _callMinimizedToCompact = false;
            StopCallDurationTimer();
            SetCompactCallAnimation(false);
            if (_incomingCallRinging)
            {
                _incomingCallRinging = false;
                if (!_headless) AirDropSoundPlayer.StopIncomingCallTune();
            }
            CallSilentBadge.Visibility = Visibility.Collapsed;
            CallTuneBtn.Visibility = Visibility.Collapsed;
            SetCallAnimations(ringing: false, active: false);
            return;
        }
        bool isIncoming = string.Equals(call.State, "Incoming", StringComparison.OrdinalIgnoreCase);
        bool isOutgoing = string.Equals(call.State, "Outgoing", StringComparison.OrdinalIgnoreCase);
        bool isActive = string.Equals(call.State, "Active", StringComparison.OrdinalIgnoreCase);
        bool shouldRingTune = isIncoming && _incomingCallTuneEnabled && !call.IsSilent;

        if (shouldRingTune)
        {
            if (!_incomingCallRinging)
            {
                _incomingCallRinging = true;
                if (!_headless) AirDropSoundPlayer.StartIncomingCallTune();
            }
        }
        else if (_incomingCallRinging)
        {
            _incomingCallRinging = false;
            if (!_headless) AirDropSoundPlayer.StopIncomingCallTune();
        }

        CallCallerText.Text = string.IsNullOrWhiteSpace(call.CallerName) ? "Mobile Call" : call.CallerName;
        UpdateLiveCallDurationUi(call);

        CallSilentBadge.Visibility = call.IsSilent ? Visibility.Visible : Visibility.Collapsed;
        CallTuneBtn.Visibility = isIncoming && !call.IsSilent ? Visibility.Visible : Visibility.Collapsed;
        if (CallAudioBtn is not null && CallAudioGlyph is not null && CallAudioLabel is not null)
        {
            CallAudioBtn.Visibility = (isActive || isOutgoing || isIncoming) ? Visibility.Visible : Visibility.Collapsed;
            var audioFgKey = call.AudioOnPc ? "NotchSuccess" : "NotchText";
            if (CallAudioPhoneIcon is not null)
            {
                CallAudioPhoneIcon.Visibility = call.AudioOnPc ? Visibility.Collapsed : Visibility.Visible;
                CallAudioPhoneIcon.SetResourceReference(BrandIcon.ForegroundProperty, audioFgKey);
                CallAudioGlyph.Visibility = call.AudioOnPc ? Visibility.Visible : Visibility.Collapsed;
                CallAudioGlyph.Text = "\uE7F6";
            }
            else
            {
                CallAudioGlyph.Text = call.AudioOnPc ? "\uE7F6" : "\uE8EA";
            }
            CallAudioLabel.Text = call.AudioOnPc ? "PC" : "Phone";
            CallAudioBtn.SetResourceReference(BorderBrushProperty, call.AudioOnPc ? "NotchSuccess" : "NotchChipBorder");
            CallAudioBtn.SetResourceReference(BackgroundProperty, call.AudioOnPc ? "NotchSuccessSubtle" : "NotchChipBg");
            CallAudioLabel.SetResourceReference(TextBlock.ForegroundProperty, audioFgKey);
            CallAudioGlyph.SetResourceReference(TextBlock.ForegroundProperty, audioFgKey);
            CallAudioBtn.ToolTip = call.AudioOnPc
                ? "Audio on PC (Speaker + Mic) — click to transfer back to Phone"
                : "Audio on Phone — click to transfer to PC (Speaker + Mic)";
        }
        CallAnswerBtn.Visibility = isIncoming ? Visibility.Visible : Visibility.Collapsed;
        CallMuteBtn.Visibility = (isActive || isOutgoing) ? Visibility.Visible : Visibility.Collapsed;
        CallMuteBtn.Content = call.Muted ? "Unmute" : "Mute";
        CallHangupBtn.Content = isIncoming ? "Decline" : "End";
        CallWavePanel.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;

        if (isActive) StartCallDurationTimer();
        else StopCallDurationTimer();

        SetCallAnimations(ringing: isIncoming || isOutgoing, active: isActive);
    }

    void UpdateLiveCallDurationUi(IslandCallItem call)
    {
        bool isIncoming = string.Equals(call.State, "Incoming", StringComparison.OrdinalIgnoreCase);
        bool isOutgoing = string.Equals(call.State, "Outgoing", StringComparison.OrdinalIgnoreCase);
        var numPart = !string.IsNullOrWhiteSpace(call.PhoneNumber) && !string.Equals(call.PhoneNumber, call.CallerName, StringComparison.OrdinalIgnoreCase)
            ? $" · {call.PhoneNumber}" : "";
        string ringNote = call.IsSilent
            ? " · Phone Silent"
            : (!_incomingCallTuneEnabled ? " · Tune Muted" : "");
        string dur = call.StartedAtUtc is not null
            ? BluetoothCallService.FormatCallDuration(call.StartedAtUtc)
            : call.DurationText;
        string audioTag = call.AudioOnPc ? " · PC Audio" : "";
        CallStatusText.Text = isIncoming
            ? $"Incoming Call{numPart} · {call.DeviceName}{ringNote}"
            : isOutgoing
                ? $"Calling via {call.DeviceName}{numPart}..."
                : $"On Call · {dur} · {call.DeviceName}{audioTag}" + (call.Muted ? " (Muted)" : "");

        if (CompactCallTimerText is not null && CompactCallBadge?.Visibility == Visibility.Visible)
        {
            string compactDur = string.Equals(call.State, "Active", StringComparison.OrdinalIgnoreCase)
                ? dur
                : (isIncoming ? "Ring" : "Call");
            CompactCallTimerText.Text = compactDur;
            CompactCallBadge.ToolTip = $"{call.CallerName} ({compactDur}) — click to open Call card";
        }
    }

    void StartCallDurationTimer()
    {
        if (_headless) return;
        if (_callDurationTimer is null)
        {
            _callDurationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _callDurationTimer.Tick += (_, _) =>
            {
                if (_snapshot?.ActiveCall is { } c && string.Equals(c.State, "Active", StringComparison.OrdinalIgnoreCase))
                    UpdateLiveCallDurationUi(c);
                else
                    StopCallDurationTimer();
            };
        }
        if (!_callDurationTimer.IsEnabled)
            _callDurationTimer.Start();
    }

    void StopCallDurationTimer() => _callDurationTimer?.Stop();

    void SetCompactCallAnimation(bool active)
    {
        if (_headless || CompactCallGlyphScale is null) return;
        if (active && !_compactCallAnim)
        {
            _compactCallAnim = true;
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            CompactCallGlyphScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.88, 1.24, TimeSpan.FromMilliseconds(600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            CompactCallGlyphScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.88, 1.24, TimeSpan.FromMilliseconds(600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        }
        else if (!active && _compactCallAnim)
        {
            _compactCallAnim = false;
            CompactCallGlyphScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CompactCallGlyphScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CompactCallGlyphScale.ScaleX = 1.0;
            CompactCallGlyphScale.ScaleY = 1.0;
        }
    }

    void CompactCallBadge_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.03);
        _callMinimizedToCompact = false;
        _userExpanded = false;
        ReconcileMode(pulseOnChange: true);
    }

    void CallAudio_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.TogglePhoneCallAudioRoute?.Invoke();
    }

    void SetCallAnimations(bool ringing, bool active)
    {
        if (_headless || CallRing1Scale is null) return;
        if (ringing && !_callRingAnim)
        {
            _callRingAnim = true;
            var ease = new SineEase { EasingMode = EasingMode.EaseOut };
            void StartRing(Ellipse ring, ScaleTransform scale, int delayMs)
            {
                ring.BeginAnimation(OpacityProperty, new DoubleAnimation(0.75, 0.0, TimeSpan.FromMilliseconds(1150))
                {
                    BeginTime = TimeSpan.FromMilliseconds(delayMs),
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = ease
                });
                var sa = new DoubleAnimation(0.78, 1.38, TimeSpan.FromMilliseconds(1150))
                {
                    BeginTime = TimeSpan.FromMilliseconds(delayMs),
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = ease
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, sa);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, sa);
            }
            StartRing(CallRing1, CallRing1Scale, 0);
            StartRing(CallRing2, CallRing2Scale, 420);
        }
        else if (!ringing && _callRingAnim)
        {
            _callRingAnim = false;
            CallRing1.BeginAnimation(OpacityProperty, null); CallRing1.Opacity = 0;
            CallRing2.BeginAnimation(OpacityProperty, null); CallRing2.Opacity = 0;
            CallRing1Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CallRing1Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CallRing2Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CallRing2Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }

        if (active && !_callWaveAnim)
        {
            _callWaveAnim = true;
            void StartBar(ScaleTransform bar, double from, double to, int ms, int delayMs)
            {
                bar.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
                {
                    BeginTime = TimeSpan.FromMilliseconds(delayMs),
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            }
            StartBar(CallWave1, 0.35, 1.0, 320, 0);
            StartBar(CallWave2, 0.45, 1.0, 270, 90);
            StartBar(CallWave3, 0.30, 0.95, 340, 170);
            StartBar(CallWave4, 0.40, 0.90, 290, 230);
        }
        else if (!active && _callWaveAnim)
        {
            _callWaveAnim = false;
            CallWave1.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CallWave2.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CallWave3.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CallWave4.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }
    }

    void CallAnswer_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.03);
        _callbacks.AnswerPhoneCall?.Invoke();
    }

    void CallMute_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.TogglePhoneCallMute?.Invoke();
    }

    void CallHangup_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.HangupPhoneCall?.Invoke();
    }

    static (string FgKey, string BgKey) GetBatteryColorKeys(int? percent) => percent switch
    {
        int p when p < 20 => ("NotchDanger", "NotchDangerSubtle"),
        int p when p > 80 => ("NotchAccent", "NotchAccentSubtle"),
        _ => ("NotchSuccess", "NotchSuccessSubtle"),
    };

    void UpdateBluetoothUi(IslandBluetoothSnapshot? bt)
    {
        if (bt is null) return;
        bool btActualOn = bt.BluetoothEnabled && bt.SystemRadioOn;
        bool btToggling = bt.IsRadioToggling;
        if (_btSwitchPendingTarget is bool btTarget)
        {
            bool timedOut = _clock.ElapsedMilliseconds - _btSwitchPendingSinceMs > 4000;
            if ((btActualOn == btTarget && !bt.IsRadioToggling) || timedOut)
                _btSwitchPendingTarget = null;
            else
                btToggling = true;
        }
        bool shownBtOn = _btSwitchPendingTarget ?? btActualOn;
        if (BtMasterSwitch is not null)
        {
            _syncingToolsUi = true;
            try
            {
                BtMasterSwitch.IsChecked = shownBtOn;
                BtMasterSwitch.Tag = btToggling ? "Loading" : null;
            }
            finally { _syncingToolsUi = false; }
        }
        if (IslandBluetoothToggle is not null)
        {
            _syncingToolsUi = true;
            try
            {
                IslandBluetoothToggle.IsChecked = shownBtOn;
                IslandBluetoothToggle.Tag = btToggling ? "Loading" : null;
            }
            finally { _syncingToolsUi = false; }
        }

        if (!bt.BluetoothEnabled)
        {
            BtStatusText.Text = "Bluetooth is Off";
            BtCallTuneBtn.Visibility = Visibility.Collapsed;
            if (BtProfileManageBtn is not null) BtProfileManageBtn.Visibility = Visibility.Collapsed;
            BtSettingsBtn.Visibility = Visibility.Collapsed;
            BtScanBtn.Visibility = Visibility.Collapsed;
            if (BtHealBtn is not null) BtHealBtn.Visibility = Visibility.Collapsed;
            AnimateSpinIcon(BtHealSpin, false, ref _btHealSpinning, 760);
            BtOffPlaceholderCard.Visibility = Visibility.Visible;
            BtRadioOffCard.Visibility = Visibility.Collapsed;
            UpdateBluetoothPairingCard(null);
            if (BtBlockedCard is not null) BtBlockedCard.Visibility = Visibility.Collapsed;
            _btBlockedKey = null;
            BtBlockedPanel.Children.Clear();
            if (BtProfileSuiteCard is not null) BtProfileSuiteCard.Visibility = Visibility.Collapsed;
            if (BtPreviousCard is not null) BtPreviousCard.Visibility = Visibility.Collapsed;
            BtNearbyCard.Visibility = Visibility.Collapsed;
            BtDashboardPanel.Visibility = Visibility.Collapsed;
            SetSyncButtonLoading(BtSyncContactsBtn, BtSyncContactsSpin, BtSyncContactsLabel, false, ref _syncContactsSpinning);
            SetSyncButtonLoading(BtSyncRecentsBtn, BtSyncRecentsSpin, BtSyncRecentsLabel, false, ref _syncRecentsSpinning);
            SetSyncButtonLoading(BtSyncMessagesBtn, BtSyncMessagesSpin, BtSyncMessagesLabel, false, ref _syncMessagesSpinning);
            if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
                ReconcileExpandedImmediate();
            return;
        }

        BtCallTuneBtn.Visibility = Visibility.Visible;
        BtScanBtn.Visibility = Visibility.Visible;
        BtScanBtn.Content = bt.IsScanning ? "Stop" : "Scan";
        BtScanBtn.IsEnabled = bt.SystemRadioOn;
        BtScanBtn.Opacity = bt.SystemRadioOn ? 1.0 : 0.45;
        if (BtHealBtn is not null)
        {
            BtHealBtn.Visibility = bt.SystemRadioOn ? Visibility.Visible : Visibility.Collapsed;
            BtHealBtn.IsEnabled = bt.SystemRadioOn && !bt.IsHealing;
            BtHealBtn.Opacity = bt.SystemRadioOn ? 1.0 : 0.45;
            BtHealLabel.Text = bt.IsHealing ? "Healing…" : "Heal";
        }
        AnimateSpinIcon(BtHealSpin, bt.SystemRadioOn && bt.IsHealing, ref _btHealSpinning, 760);
        BtStatusText.Text = string.IsNullOrWhiteSpace(bt.StatusText)
            ? "Ready"
            : bt.StatusText;

        BtRadioOffCard.Visibility = Visibility.Collapsed;
        if (!bt.SystemRadioOn)
        {
            BtOffPlaceholderCard.Visibility = Visibility.Visible;
            BtSettingsBtn.Visibility = Visibility.Collapsed;
            if (BtProfileManageBtn is not null) BtProfileManageBtn.Visibility = Visibility.Collapsed;
            UpdateBluetoothPairingCard(null);
            if (BtBlockedCard is not null) BtBlockedCard.Visibility = Visibility.Collapsed;
            _btBlockedKey = null;
            BtBlockedPanel.Children.Clear();
            if (BtProfileSuiteCard is not null) BtProfileSuiteCard.Visibility = Visibility.Collapsed;
            if (BtPreviousCard is not null) BtPreviousCard.Visibility = Visibility.Collapsed;
            BtNearbyCard.Visibility = Visibility.Collapsed;
            BtDashboardPanel.Visibility = Visibility.Collapsed;
            SetSyncButtonLoading(BtSyncContactsBtn, BtSyncContactsSpin, BtSyncContactsLabel, false, ref _syncContactsSpinning);
            SetSyncButtonLoading(BtSyncRecentsBtn, BtSyncRecentsSpin, BtSyncRecentsLabel, false, ref _syncRecentsSpinning);
            SetSyncButtonLoading(BtSyncMessagesBtn, BtSyncMessagesSpin, BtSyncMessagesLabel, false, ref _syncMessagesSpinning);
            if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
                ReconcileExpandedImmediate();
            return;
        }

        BtOffPlaceholderCard.Visibility = Visibility.Collapsed;

        var devs = (bt.Devices ?? []).Where(d => d.Connected).ToList();
        bool hasConnected = devs.Count > 0;
        if (bt.Pairing is { Stage: "Succeeded" }) _btShowNearby = false;
        UpdateBluetoothPairingCard(bt.Pairing);

        bool showNearby = !hasConnected || _btShowNearby;
        BtSettingsBtn.Visibility = hasConnected ? Visibility.Visible : Visibility.Collapsed;
        BtSettingsBtn.Content = _btShowNearby ? "Hide Scan" : "Pair New";
        if (BtProfileManageBtn is not null)
        {
            BtProfileManageBtn.Visibility = hasConnected ? Visibility.Visible : Visibility.Collapsed;
            BtProfileManageBtn.Content = _btManageProfileOpen ? "Hide Profile" : "Profile";
        }
        BtNearbyCard.Visibility = showNearby ? Visibility.Visible : Visibility.Collapsed;
        BtDashboardPanel.Visibility = hasConnected ? Visibility.Visible : Visibility.Collapsed;

        UpdateBluetoothProfileSuite(bt, hasConnected);

        if (showNearby)
        {
            var nearby = bt.NearbyDevices ?? [];
            BtNearbyEmptyText.Visibility = nearby.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            BtNearbyScroll.Visibility = nearby.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var nKey = string.Join("|", nearby.Select(n =>
                $"{n.Id}:{n.SignalDbm}:{n.IsPaired}:{n.BluetoothAddress}:{IsNearbyItemConnecting(n, bt)}"));
            if (nKey != _btNearbyKey)
            {
                _btNearbyKey = nKey;
                BtNearbyPanel.Children.Clear();
                for (int i = 0; i < nearby.Count; i++)
                    BtNearbyPanel.Children.Add(BuildBluetoothNearbyRow(nearby[i], bt, isLast: i == nearby.Count - 1));
                if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
                    ReconcileExpandedImmediate();
            }
        }
        bool showPrevCard = !hasConnected &&
            !bt.StrictProfileOnly &&
            (bt.ApprovedProfiles?.Count ?? 0) == 0 &&
            !string.IsNullOrWhiteSpace(bt.LastDeviceName);
        if (BtPreviousCard is not null)
        {
            var prevVis = BtPreviousCard.Visibility;
            BtPreviousCard.Visibility = showPrevCard ? Visibility.Visible : Visibility.Collapsed;
            if (showPrevCard)
            {
                BtPrevNameText.Text = bt.LastDeviceName;
                BtPrevStatusText.Text = bt.IsAutoConnecting
                    ? "Connecting automatically over Bluetooth…"
                    : (bt.AutoConnectEnabled ? "Previously connected · Offline" : "Previously connected · Auto-connect off");
                BtPrevRetryBtn.IsEnabled = bt.CanRetryLastDevice && !bt.IsAutoConnecting;
                BtPrevRetryLabel.Text = bt.IsAutoConnecting ? "Connecting…" : "Retry";
                _syncingBtAutoToggle = true;
                try { BtAutoConnectToggle.IsChecked = bt.AutoConnectEnabled; }
                finally { _syncingBtAutoToggle = false; }
                AnimateSpinIcon(BtPrevRetrySpin, bt.IsAutoConnecting, ref _syncPrevRetrySpinning, 760);
            }
            else
            {
                AnimateSpinIcon(BtPrevRetrySpin, false, ref _syncPrevRetrySpinning, 760);
            }
            if (prevVis != BtPreviousCard.Visibility && _mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
                ReconcileExpandedImmediate();
        }

        if (!hasConnected)
        {
            SetSyncButtonLoading(BtSyncContactsBtn, BtSyncContactsSpin, BtSyncContactsLabel, false, ref _syncContactsSpinning);
            SetSyncButtonLoading(BtSyncRecentsBtn, BtSyncRecentsSpin, BtSyncRecentsLabel, false, ref _syncRecentsSpinning);
            SetSyncButtonLoading(BtSyncMessagesBtn, BtSyncMessagesSpin, BtSyncMessagesLabel, false, ref _syncMessagesSpinning);
            return;
        }

        if (_selectedBtDeviceId is null || devs.All(d => !string.Equals(d.Id, _selectedBtDeviceId, StringComparison.Ordinal)))
            _selectedBtDeviceId = devs[0].Id;

        var active = devs.FirstOrDefault(d => string.Equals(d.Id, _selectedBtDeviceId, StringComparison.Ordinal)) ?? devs[0];

        var dKey = string.Join("|", devs.Select(d => $"{d.Id}:{d.BatteryPercent}:{d.IsBatteryPending}:{d.SupportsCalls}:{d.IsCharging}:{d.ChargeDelta}")) + $"::{active.Id}";
        if (dKey != _btDevicesKey)
        {
            _btDevicesKey = dKey;
            BtDeviceSelectorPanel.Children.Clear();
            BtDeviceSelectorPanel.Visibility = devs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (devs.Count > 1)
            {
                foreach (var dev in devs)
                {
                    bool isSel = string.Equals(dev.Id, active.Id, StringComparison.Ordinal);
                    var chip = new Button
                    {
                        Style = (Style)FindResource(isSel ? "SuccessPill" : "PillBtn"),
                        Content = dev.BatteryPercent is int b ? $"{dev.Name} · {b}%" : dev.Name,
                        Padding = new Thickness(9, 4, 9, 4),
                        FontSize = 10,
                        Margin = new Thickness(0, 0, 5, 4),
                    };
                    chip.Click += (_, ev) =>
                    {
                        ev.Handled = true;
                        _selectedBtDeviceId = dev.Id;
                        _btDevicesKey = null;
                        if (_snapshot?.Bluetooth is not null) UpdateBluetoothUi(_snapshot.Bluetooth);
                    };
                    BtDeviceSelectorPanel.Children.Add(chip);
                }
            }

            bool isDashPhone = string.Equals(active.Kind, "Phone", StringComparison.OrdinalIgnoreCase);
            BtDashPhoneIcon.Visibility = isDashPhone ? Visibility.Visible : Visibility.Collapsed;
            BtDashDeviceGlyph.Visibility = isDashPhone ? Visibility.Collapsed : Visibility.Visible;
            BtDashDeviceGlyph.Text = active.Kind switch
            {
                "Audio" => "\uE7F6",
                _ => "\uE702"
            };
            BtDashNameText.Text = active.Name;
            BtDashSubText.Text = $"{active.Kind}" + (active.SupportsCalls ? " · Calling Ready" : "") + (active.IsCharging ? " · Charging" : " · Connected");

            var (fgKey, bgKey) = active.IsCharging ? ("NotchSuccess", "NotchSuccessSubtle") : GetBatteryColorKeys(active.BatteryPercent);
            BtDashDeviceBadge.SetResourceReference(Border.BackgroundProperty, bgKey);
            BtDashDeviceGlyph.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            BtDashPhoneIcon.SetResourceReference(BrandIcon.ForegroundProperty, fgKey);
            BtDashSubText.SetResourceReference(TextBlock.ForegroundProperty, fgKey);

            if (active.BatteryPercent is int bat)
            {
                BtDashBatteryBadge.Visibility = Visibility.Visible;
                BtDashBatteryBadge.SetResourceReference(Border.BackgroundProperty, bgKey);
                BtDashBatteryIcon.Text = active.IsCharging ? "\uE945" : "\uE83F";
                BtDashBatteryIcon.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
                BtDashBatteryText.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
                BtDashBatteryText.Text = $"{bat}%";
                BtDashBatteryText.Visibility = Visibility.Visible;
                BtDashBatteryLoadingBar.Visibility = Visibility.Collapsed;
                SetBatteryLoadBarAnimation(BtDashBatteryLoadSlide, 28, 12, false, ref _btDashBatteryLoadingAnim);
            }
            else if (active.IsBatteryPending)
            {
                BtDashBatteryBadge.Visibility = Visibility.Visible;
                BtDashBatteryBadge.SetResourceReference(Border.BackgroundProperty, "NotchAccentSubtle");
                BtDashBatteryIcon.Text = "\uE83F";
                BtDashBatteryIcon.SetResourceReference(TextBlock.ForegroundProperty, "NotchAccent");
                BtDashBatteryText.Visibility = Visibility.Collapsed;
                BtDashBatteryLoadingBar.Visibility = Visibility.Visible;
                SetBatteryLoadBarAnimation(BtDashBatteryLoadSlide, 28, 12, true, ref _btDashBatteryLoadingAnim);
            }
            else
            {
                BtDashBatteryBadge.Visibility = Visibility.Collapsed;
                BtDashBatteryLoadingBar.Visibility = Visibility.Collapsed;
                BtDashBatteryText.Visibility = Visibility.Visible;
                SetBatteryLoadBarAnimation(BtDashBatteryLoadSlide, 28, 12, false, ref _btDashBatteryLoadingAnim);
            }

            if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
                ReconcileExpandedImmediate();
        }

        UpdateBluetoothContactsList(bt, active.Name);
        UpdateBluetoothRecentsList(bt);
        UpdateBluetoothMessagesList(bt);
        UpdateBluetoothNotificationsList(bt);
    }

    void UpdateBluetoothRecentsList(IslandBluetoothSnapshot bt)
    {
        SetSyncButtonLoading(BtSyncRecentsBtn, BtSyncRecentsSpin, BtSyncRecentsLabel, bt.IsSyncingRecents, ref _syncRecentsSpinning);
        var recents = (bt.Recents ?? []).Take(50).ToList();
        int missedTotal = recents.Count(r => string.Equals(r.CallType, "Missed", StringComparison.OrdinalIgnoreCase));
        var baseStatus = !string.IsNullOrWhiteSpace(bt.RecentsStatus)
            ? bt.RecentsStatus
            : "Phone call history over Bluetooth";
        BtRecentsStatusText.Text = missedTotal > 0 && !baseStatus.Contains("missed", StringComparison.OrdinalIgnoreCase)
            ? $"{baseStatus} · {missedTotal} missed"
            : baseStatus;
        BtRecentsRepairBtn.Visibility = recents.Count == 0 && bt.ContactsSyncFailed ? Visibility.Visible : Visibility.Collapsed;
        BtRecentsEmptyText.Visibility = recents.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtRecentsScroll.Visibility = recents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var rKey = string.Join("|", recents.Select(r => $"{r.Name}:{r.Phone}:{r.CallType}:{r.TimestampText}")) + $"::{bt.RecentsStatus}";
        if (rKey == _btRecentsKey) return;
        _btRecentsKey = rKey;
        BtRecentsPanel.Children.Clear();
        for (int i = 0; i < recents.Count; i++)
            BtRecentsPanel.Children.Add(BuildBluetoothRecentRow(recents[i], isLast: i == recents.Count - 1));
        if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
            ReconcileExpandedImmediate();
    }

    void UpdateBluetoothContactsList(IslandBluetoothSnapshot bt, string deviceName)
    {
        SetSyncButtonLoading(BtSyncContactsBtn, BtSyncContactsSpin, BtSyncContactsLabel, bt.IsSyncingContacts, ref _syncContactsSpinning);
        BtContactsStatusText.Text = !string.IsNullOrWhiteSpace(bt.ContactsStatus)
            ? bt.ContactsStatus
            : "Tap Call on any contact or dial a number";
        BtContactsRepairBtn.Visibility = bt.ContactsSyncFailed ? Visibility.Visible : Visibility.Collapsed;

        var filter = BtContactSearchBox.Text?.Trim() ?? "";
        var contacts = (bt.Contacts ?? [])
            .Where(c => string.IsNullOrEmpty(filter) ||
                        c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        c.Phone.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Take(40)
            .ToList();

        BtContactsEmptyText.Visibility = contacts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtContactsScroll.Visibility = contacts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var cKey = filter + "::" + string.Join("|", contacts.Select(c => $"{c.Name}:{c.Phone}:{c.Source}")) + $"::{deviceName}:{bt.ContactsSyncFailed}";
        if (cKey == _btContactsKey) return;
        _btContactsKey = cKey;
        BtContactsPanel.Children.Clear();
        for (int i = 0; i < contacts.Count; i++)
            BtContactsPanel.Children.Add(BuildBluetoothContactRow(contacts[i], isLast: i == contacts.Count - 1));
        if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
            ReconcileExpandedImmediate();
    }

    void UpdateBluetoothMessagesList(IslandBluetoothSnapshot bt)
    {
        SetSyncButtonLoading(BtSyncMessagesBtn, BtSyncMessagesSpin, BtSyncMessagesLabel, bt.IsSyncingMessages, ref _syncMessagesSpinning);
        BtMessagesStatusText.Text = !string.IsNullOrWhiteSpace(bt.MessagesStatus)
            ? bt.MessagesStatus
            : "Instant phone messages & SMS";
        BtMsgsRepairBtn.Visibility = bt.MessagesPermissionNeeded ? Visibility.Visible : Visibility.Collapsed;

        var msgs = (bt.Messages ?? []).Take(25).ToList();
        BtMessagesEmptyText.Visibility = msgs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtMessagesScroll.Visibility = msgs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var mKey = string.Join("|", msgs.Select(m => $"{m.Id}:{m.Sender}:{m.Recipient}:{m.Body}:{m.IsOutgoing}:{m.IsUnread}:{m.TimestampText}")) + $"::{bt.MessagesPermissionNeeded}";
        if (mKey == _btMessagesKey) return;
        _btMessagesKey = mKey;
        BtMessagesPanel.Children.Clear();
        for (int i = 0; i < msgs.Count; i++)
            BtMessagesPanel.Children.Add(BuildBluetoothMessageRow(msgs[i], isLast: i == msgs.Count - 1));
        if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
            ReconcileExpandedImmediate();
    }

    void UpdateBluetoothNotificationsList(IslandBluetoothSnapshot bt)
    {
        var notifs = (bt.Notifications ?? []).Take(4).ToList();
        BtNotifsEmptyText.Visibility = notifs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtNotifClearBtn.Visibility = notifs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var nKey = string.Join("|", notifs.Select(n => $"{n.Uid}:{n.Title}:{n.Message}"));
        if (nKey == _btNotifsKey) return;
        _btNotifsKey = nKey;
        BtNotifsPanel.Children.Clear();
        for (int i = 0; i < notifs.Count; i++)
            BtNotifsPanel.Children.Add(BuildBluetoothNotificationRow(notifs[i], isLast: i == notifs.Count - 1));
        if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
            ReconcileExpandedImmediate();
    }

    UIElement BuildBluetoothMessageRow(IslandBluetoothMessageItem m, bool isLast)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 4),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = "Click to open full message",
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, m.IsUnread && !m.IsOutgoing ? "NotchAccent" : "NotchTileStroke");
        card.MouseLeftButtonUp += (_, ev) =>
        {
            ev.Handled = true;
            PulseBounce(1.015);
            if (m.IsUnread)
                _callbacks.AcknowledgeUnreadMessages?.Invoke();
            OpenBluetoothDetail(new BtDetailItem(
                Sender: m.Sender,
                TargetRecipient: m.IsOutgoing ? m.Recipient : m.Sender,
                Body: m.Body,
                Meta: $"{m.SourceApp} · {m.TimestampText}",
                IsMessage: true,
                IsOutgoing: m.IsOutgoing));
        };

        var stack = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var timeTxt = new TextBlock { Text = $"{m.SourceApp} · {m.TimestampText} · Open ›", FontSize = 9.5 };
        timeTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextMuted");
        DockPanel.SetDock(timeTxt, Dock.Right);
        top.Children.Add(timeTxt);

        var senderWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (m.IsUnread && !m.IsOutgoing)
        {
            var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, "NotchAccent");
            senderWrap.Children.Add(dot);
        }
        var who = m.IsOutgoing ? $"To {m.Recipient}" : m.Sender;
        var senderTxt = new TextBlock { Text = who, FontSize = 11, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        senderTxt.SetResourceReference(TextBlock.ForegroundProperty, m.IsOutgoing || m.IsUnread ? "NotchAccent" : "NotchText");
        senderWrap.Children.Add(senderTxt);
        top.Children.Add(senderWrap);
        stack.Children.Add(top);

        var bodyTxt = new TextBlock
        {
            Text = m.Body,
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 36,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        bodyTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextSub");
        stack.Children.Add(bodyTxt);

        card.Child = stack;
        return card;
    }

    UIElement BuildBluetoothNotificationRow(IslandBluetoothNotificationItem n, bool isLast)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 4),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = "Click to read full notification",
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");
        card.MouseLeftButtonUp += (_, ev) =>
        {
            ev.Handled = true;
            PulseBounce(1.015);
            OpenBluetoothDetail(new BtDetailItem(
                Sender: string.IsNullOrWhiteSpace(n.Title) ? n.AppName : n.Title,
                TargetRecipient: n.Title,
                Body: string.IsNullOrWhiteSpace(n.Message) ? n.Title : n.Message,
                Meta: $"{n.AppName} · {n.TimestampText}",
                IsMessage: n.IsMessage,
                IsOutgoing: false));
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        var silentTag = n.IsSilent ? " · Silent" : "";
        var head = new TextBlock
        {
            Text = $"{n.AppName} · {n.Title} ({n.TimestampText}{silentTag})",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        head.SetResourceReference(TextBlock.ForegroundProperty, "NotchText");
        stack.Children.Add(head);

        if (!string.IsNullOrWhiteSpace(n.Message))
        {
            var body = new TextBlock
            {
                Text = n.Message,
                FontSize = 10,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
            };
            body.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextSub");
            stack.Children.Add(body);
        }
        Grid.SetColumn(stack, 0);
        grid.Children.Add(stack);

        var clearBtn = new Button
        {
            Style = (Style)FindResource("PillBtn"),
            Content = "×",
            Padding = new Thickness(7, 2, 7, 2),
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Dismiss notification",
        };
        clearBtn.Click += (_, ev) =>
        {
            ev.Handled = true;
            _callbacks.DismissBluetoothNotification?.Invoke(n.Uid);
        };
        Grid.SetColumn(clearBtn, 1);
        grid.Children.Add(clearBtn);

        card.Child = grid;
        return card;
    }

    static string NormalizeBtRowName(string? n) =>
        (n ?? "").Replace('\u2019', '\'').Replace('\u2018', '\'').Replace('\uFF07', '\'').Trim();

    static bool IsNearbyItemConnecting(IslandBluetoothNearbyItem item, IslandBluetoothSnapshot bt) =>
        !string.IsNullOrWhiteSpace(bt.ConnectingDeviceName) &&
        string.Equals(NormalizeBtRowName(item.Name), NormalizeBtRowName(bt.ConnectingDeviceName), StringComparison.OrdinalIgnoreCase);

    UIElement BuildSpinButtonContent(string glyphChar, string labelText, bool spinning, string? fgResourceKey = null)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (spinning)
        {
            var rot = new RotateTransform();
            var glyph = new TextBlock
            {
                Text = glyphChar,
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 10,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = rot,
            };
            if (fgResourceKey is not null)
                glyph.SetResourceReference(TextBlock.ForegroundProperty, fgResourceKey);
            if (!_headless)
            {
                var anim = new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(720))
                {
                    RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                };
                rot.BeginAnimation(RotateTransform.AngleProperty, anim);
            }
            stack.Children.Add(glyph);
        }
        var txt = new TextBlock { Text = labelText, VerticalAlignment = VerticalAlignment.Center };
        if (fgResourceKey is not null)
            txt.SetResourceReference(TextBlock.ForegroundProperty, fgResourceKey);
        stack.Children.Add(txt);
        return stack;
    }

    UIElement BuildBluetoothNearbyRow(IslandBluetoothNearbyItem item, IslandBluetoothSnapshot bt, bool isLast)
    {
        bool isRowConnecting = item.IsPaired && IsNearbyItemConnecting(item, bt);
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 5),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, isRowConnecting ? "NotchAccent" : "NotchTileStroke");
        card.MouseLeftButtonUp += (_, ev) =>
        {
            ev.Handled = true;
            if (isRowConnecting) return;
            PulseBounce(1.02);
            _callbacks.PairOrConnectBluetoothDevice?.Invoke(item);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string glyph = item.Kind switch
        {
            "Phone" => "\uE8EA",
            "Audio" => "\uE7F6",
            _ => "\uE702"
        };
        var badge = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        badge.SetResourceReference(Border.BackgroundProperty, "NotchChipBg");
        if (string.Equals(item.Kind, "Phone", StringComparison.OrdinalIgnoreCase))
        {
            var phoneVec = new BrandIcon
            {
                Kind = BrandIconKind.IPhone,
                Width = 13,
                Height = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            phoneVec.SetResourceReference(BrandIcon.ForegroundProperty, "NotchTextSub");
            badge.Child = phoneVec;
        }
        else
        {
            var icon = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextSub");
            badge.Child = icon;
        }
        Grid.SetColumn(badge, 0);
        grid.Children.Add(badge);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameTxt = new TextBlock
        {
            Text = item.Name,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchText");
        var subTxt = new TextBlock
        {
            Text = item.IsPaired ? $"{item.Kind} · Paired · Live ({item.SignalDbm} dBm)" : $"{item.Kind} · Live ({item.SignalDbm} dBm)",
            FontSize = 9.5,
        };
        subTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextMuted");
        info.Children.Add(nameTxt);
        info.Children.Add(subTxt);
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        if (item.IsPaired)
        {
            var connBtn = new Button
            {
                Style = (Style)FindResource("AccentPill"),
                Content = isRowConnecting
                    ? BuildSpinButtonContent("\uE72C", "Connecting…", spinning: true)
                    : BuildSpinButtonContent("\uE72C", "Connect", spinning: false),
                IsEnabled = !isRowConnecting,
                Opacity = isRowConnecting ? 0.78 : 1.0,
                Padding = new Thickness(10, 3.5, 10, 3.5),
                FontSize = 10,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            connBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                if (isRowConnecting) return;
                PulseBounce(1.02);
                _callbacks.PairOrConnectBluetoothDevice?.Invoke(item);
            };
            Grid.SetColumn(connBtn, 2);
            grid.Children.Add(connBtn);
        }
        else
        {
            var actionChip = new TextBlock
            {
                Text = "Pair & Add",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0),
            };
            actionChip.SetResourceReference(TextBlock.ForegroundProperty, "NotchAccent");
            Grid.SetColumn(actionChip, 2);
            grid.Children.Add(actionChip);
        }

        card.Child = grid;
        return card;
    }

    static string GetBlockedDeviceKey(IslandBluetoothBlockedItem b) =>
        $"{b.Id}|{b.Name}|{b.BluetoothAddress}";

    void UpdateBluetoothProfileSuite(IslandBluetoothSnapshot bt, bool hasApprovedConnected)
    {
        var visibleBlocked = (bt.BlockedDevices ?? [])
            .Where(b => !_dismissedBlockedKeys.Contains(GetBlockedDeviceKey(b)))
            .ToList();
        var approved = bt.ApprovedProfiles ?? [];

        if (BtBlockedCard is not null)
        {
            var prevBlkVis = BtBlockedCard.Visibility;
            bool showBlocked = bt.StrictProfileOnly && visibleBlocked.Count > 0 && (!hasApprovedConnected || _btManageProfileOpen);
            BtBlockedCard.Visibility = showBlocked ? Visibility.Visible : Visibility.Collapsed;
            var blkKey = string.Join("|", visibleBlocked.Select(b => $"{b.Id}:{b.Name}:{b.Kind}:{b.BluetoothAddress}"));
            if (blkKey != _btBlockedKey)
            {
                _btBlockedKey = blkKey;
                BtBlockedPanel.Children.Clear();
                for (int i = 0; i < visibleBlocked.Count; i++)
                    BtBlockedPanel.Children.Add(BuildBluetoothBlockedRow(visibleBlocked[i], isLast: i == visibleBlocked.Count - 1));
            }
            if (prevBlkVis != BtBlockedCard.Visibility && _mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
                ReconcileExpandedImmediate();
        }

        if (BtProfileSuiteCard is null) return;
        var prevSuiteVis = BtProfileSuiteCard.Visibility;
        bool showSuite = !hasApprovedConnected || _btManageProfileOpen;
        BtProfileSuiteCard.Visibility = showSuite ? Visibility.Visible : Visibility.Collapsed;

        _syncingStrictProfile = true;
        try { BtStrictProfileToggle.IsChecked = bt.StrictProfileOnly; }
        finally { _syncingStrictProfile = false; }

        BtProfileSuiteSubText.Visibility = Visibility.Collapsed;

        BtApprovedEmptyText.Visibility = approved.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtApprovedScroll.Visibility = approved.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var profKey = string.Join("|", approved.Select(p =>
            $"{p.ProfileKey}:{p.IsConnected}:{p.BatteryPercent}:{p.IsCharging}:{p.AutoConnect}:{p.AllowCalls}:{p.AllowMessagesAndContacts}:{p.AllowNotifications}:{p.AllowMediaAndBattery}:{string.Equals(bt.ConnectingProfileKey, p.ProfileKey, StringComparison.OrdinalIgnoreCase)}:{string.Equals(bt.FailedProfileKey, p.ProfileKey, StringComparison.OrdinalIgnoreCase)}:{bt.FailedReason}"));
        if (profKey != _btApprovedKey)
        {
            _btApprovedKey = profKey;
            BtApprovedPanel.Children.Clear();
            for (int i = 0; i < approved.Count; i++)
                BtApprovedPanel.Children.Add(BuildBluetoothApprovedProfileRow(approved[i], bt, isLast: i == approved.Count - 1));
        }

        if (prevSuiteVis != BtProfileSuiteCard.Visibility && _mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
            ReconcileExpandedImmediate();
    }

    UIElement BuildBluetoothBlockedRow(IslandBluetoothBlockedItem item, bool isLast)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 4),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement blockedIcon;
        if (string.Equals(item.Kind, "Phone", StringComparison.OrdinalIgnoreCase))
        {
            var phoneVec = new BrandIcon
            {
                Kind = BrandIconKind.IPhone,
                Width = 13,
                Height = 13,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            phoneVec.SetResourceReference(BrandIcon.ForegroundProperty, "NotchDanger");
            blockedIcon = phoneVec;
        }
        else
        {
            var glyph = new TextBlock
            {
                Text = "\uE7F6",
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "NotchDanger");
            blockedIcon = glyph;
        }
        Grid.SetColumn(blockedIcon, 0);
        grid.Children.Add(blockedIcon);

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var title = new TextBlock
        {
            Text = $"{item.Name} · {item.Kind}",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "NotchText");
        var sub = new TextBlock
        {
            Text = item.Reason,
            FontSize = 9.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "NotchDanger");
        stack.Children.Add(title);
        stack.Children.Add(sub);
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        var rowActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var cancelBtn = new Button
        {
            Style = (Style)FindResource("PillBtn"),
            Content = "Cancel",
            Padding = new Thickness(8, 3.5, 8, 3.5),
            FontSize = 10,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"Dismiss {item.Name} alert",
        };
        cancelBtn.Click += (_, ev) =>
        {
            ev.Handled = true;
            PulseBounce(1.02);
            _dismissedBlockedKeys.Add(GetBlockedDeviceKey(item));
            if (_snapshot?.Bluetooth is not null) UpdateBluetoothUi(_snapshot.Bluetooth);
        };
        var approveBtn = new Button
        {
            Style = (Style)FindResource("PillBtn"),
            Content = "Approve",
            Padding = new Thickness(9, 3.5, 9, 3.5),
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Authorize and add this device to AiroNotch's custom profile",
        };
        approveBtn.Click += (_, ev) =>
        {
            ev.Handled = true;
            PulseBounce(1.02);
            _callbacks.ApproveBlockedBluetoothDevice?.Invoke(item);
        };
        rowActions.Children.Add(cancelBtn);
        rowActions.Children.Add(approveBtn);
        Grid.SetColumn(rowActions, 2);
        grid.Children.Add(rowActions);

        card.Child = grid;
        return card;
    }

    UIElement BuildBluetoothApprovedProfileRow(IslandBluetoothApprovedProfileItem prof, IslandBluetoothSnapshot bt, bool isLast)
    {
        bool isRowConnecting = !prof.IsConnected &&
            string.Equals(bt.ConnectingProfileKey, prof.ProfileKey, StringComparison.OrdinalIgnoreCase);
        bool isRowFailed = !prof.IsConnected && !isRowConnecting &&
            string.Equals(bt.FailedProfileKey, prof.ProfileKey, StringComparison.OrdinalIgnoreCase);

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 5),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty,
            prof.IsConnected ? "NotchSuccess"
            : isRowConnecting ? "NotchAccent"
            : isRowFailed ? "NotchDanger"
            : "NotchTileStroke");

        var root = new StackPanel();

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        var nameRun = new System.Windows.Documents.Run(prof.Name);
        nameRun.SetResourceReference(System.Windows.Documents.Run.ForegroundProperty, "NotchText");
        title.Inlines.Add(nameRun);
        var stateText = prof.IsConnected
            ? (prof.BatteryPercent is int pct ? $" · Connected · {pct}%" : " · Connected")
            : isRowConnecting
                ? " · Connecting…"
                : isRowFailed
                    ? $" · {(string.IsNullOrWhiteSpace(bt.FailedReason) ? "Offline" : bt.FailedReason)}"
                    : " · Disconnected";
        var stateRun = new System.Windows.Documents.Run(stateText);
        stateRun.SetResourceReference(System.Windows.Documents.Run.ForegroundProperty,
            prof.IsConnected ? "NotchSuccess"
            : isRowConnecting ? "NotchAccent"
            : "NotchDanger");
        title.Inlines.Add(stateRun);
        Grid.SetColumn(title, 0);
        top.Children.Add(title);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!prof.IsConnected)
        {
            var connBtn = new Button
            {
                Style = (Style)FindResource("AccentPill"),
                Content = isRowConnecting
                    ? BuildSpinButtonContent("\uE72C", "Connecting…", spinning: true)
                    : BuildSpinButtonContent("\uE72C", isRowFailed ? "Retry" : "Connect", spinning: false),
                IsEnabled = !isRowConnecting,
                Opacity = isRowConnecting ? 0.78 : 1.0,
                Padding = new Thickness(9, 3.5, 9, 3.5),
                FontSize = 10,
                Margin = new Thickness(0, 0, 5, 0),
            };
            connBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                if (isRowConnecting) return;
                PulseBounce(1.02);
                _callbacks.ConnectApprovedBluetoothDevice?.Invoke(prof.ProfileKey);
            };
            btns.Children.Add(connBtn);
        }
        var removeBtn = new Button
        {
            Style = (Style)FindResource("DangerPill"),
            Content = "Remove",
            Padding = new Thickness(8, 3.5, 8, 3.5),
            FontSize = 10,
            ToolTip = "Revoke access and remove device from AiroNotch",
        };
        removeBtn.Click += (_, ev) =>
        {
            ev.Handled = true;
            PulseBounce(1.02);
            _callbacks.RemoveApprovedBluetoothDevice?.Invoke(prof.ProfileKey);
        };
        btns.Children.Add(removeBtn);
        Grid.SetColumn(btns, 1);
        top.Children.Add(btns);
        root.Children.Add(top);

        var permsWrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void AddPermChip(string label, string permKey, bool active)
        {
            var chip = new Button
            {
                Style = (Style)FindResource(active ? "SuccessPill" : "PillBtn"),
                Content = label,
                Padding = new Thickness(7, 2.5, 7, 2.5),
                FontSize = 9.5,
                Margin = new Thickness(0, 0, 4, 3),
                ToolTip = $"Toggle {label} access for {prof.Name}",
            };
            chip.Click += (_, ev) =>
            {
                ev.Handled = true;
                PulseBounce(1.015);
                _callbacks.SetBluetoothProfilePermission?.Invoke(prof.ProfileKey, permKey, !active);
            };
            permsWrap.Children.Add(chip);
        }
        AddPermChip("Calls", "calls", prof.AllowCalls);
        AddPermChip("Contacts & SMS", "messages", prof.AllowMessagesAndContacts);
        AddPermChip("Alerts", "notifications", prof.AllowNotifications);
        AddPermChip("Battery", "media", prof.AllowMediaAndBattery);
        AddPermChip("Auto-Connect", "auto", prof.AutoConnect);
        root.Children.Add(permsWrap);

        card.Child = root;
        return card;
    }

    StackPanel BuildContactActionIcons(string displayName, string phone)
    {
        var btnStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var iconFont = (FontFamily)FindResource("IconFont");

        var msgBtn = new Button
        {
            Style = (Style)FindResource("PillBtn"),
            Width = 28,
            Height = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"Message {displayName} ({phone})",
            Content = new TextBlock
            {
                Text = "\uE8BD",
                FontFamily = iconFont,
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        msgBtn.SetResourceReference(Button.BackgroundProperty, "NotchAccentSubtle");
        msgBtn.SetResourceReference(Button.BorderBrushProperty, "NotchAccent");
        msgBtn.SetResourceReference(Button.ForegroundProperty, "NotchAccent");
        msgBtn.Click += (_, ev) =>
        {
            ev.Handled = true;
            PulseBounce(1.02);
            BtSubMessagesBtn.IsChecked = true;
            BtMsgToBox.Text = phone;
            BtMessagesStatusText.Text = $"Messaging {displayName} ({phone})";
            ReconcileExpandedImmediate();
            BtMsgBodyBox.Focus();
        };

        var callBtn = new Button
        {
            Style = (Style)FindResource("SuccessPill"),
            Width = 28,
            Height = 26,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"Call {displayName} ({phone})",
            Content = new TextBlock
            {
                Text = "\uE717",
                FontFamily = iconFont,
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        callBtn.Click += (_, ev) =>
        {
            ev.Handled = true;
            PulseBounce(1.02);
            _userExpanded = false;
            _callbacks.DialPhoneCall?.Invoke(phone);
        };

        btnStrip.Children.Add(msgBtn);
        btnStrip.Children.Add(callBtn);
        return btnStrip;
    }

    UIElement BuildBluetoothContactRow(IslandBluetoothContactItem contact, bool isLast)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 4),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var avatar = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        avatar.SetResourceReference(Border.BackgroundProperty, "NotchAccentSubtle");
        var initials = string.IsNullOrWhiteSpace(contact.Name) ? "?" : contact.Name.Trim()[..1].ToUpperInvariant();
        var avTxt = new TextBlock
        {
            Text = initials,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        avTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchAccent");
        avatar.Child = avTxt;
        Grid.SetColumn(avatar, 0);
        grid.Children.Add(avatar);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var nameTxt = new TextBlock
        {
            Text = contact.Name,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchText");
        var subTxt = new TextBlock
        {
            Text = $"{contact.Phone} · {contact.Source}",
            FontSize = 9.5,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        subTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextMuted");
        info.Children.Add(nameTxt);
        info.Children.Add(subTxt);
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var btnStrip = BuildContactActionIcons(contact.Name, contact.Phone);
        Grid.SetColumn(btnStrip, 2);
        grid.Children.Add(btnStrip);

        card.Child = grid;
        return card;
    }

    UIElement BuildBluetoothRecentRow(IslandBluetoothRecentCallItem item, bool isLast)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 4),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "NotchSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "NotchTileStroke");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var (fgKey, bgKey, glyph) = item.CallType switch
        {
            "Missed" => ("NotchDanger", "NotchDangerSubtle", ""),
            "Outgoing" => ("NotchAccent", "NotchAccentSubtle", "\uE72A"),
            _ => ("NotchSuccess", "NotchSuccessSubtle", "\uE717"),
        };

        var avatar = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        avatar.SetResourceReference(Border.BackgroundProperty, bgKey);
        if (string.Equals(item.CallType, "Missed", StringComparison.OrdinalIgnoreCase))
        {
            var missedVec = new BrandIcon
            {
                Kind = BrandIconKind.MissedCall,
                Width = 13,
                Height = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            missedVec.SetResourceReference(BrandIcon.ForegroundProperty, fgKey);
            avatar.Child = missedVec;
        }
        else
        {
            var avIcon = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            avIcon.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            avatar.Child = avIcon;
        }
        Grid.SetColumn(avatar, 0);
        grid.Children.Add(avatar);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var nameTxt = new TextBlock
        {
            Text = item.Name,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameTxt.SetResourceReference(TextBlock.ForegroundProperty, item.CallType == "Missed" ? "NotchDanger" : "NotchText");

        var subParts = new List<string> { item.CallType };
        if (!string.IsNullOrWhiteSpace(item.TimestampText) && !string.Equals(item.TimestampText, item.CallType, StringComparison.OrdinalIgnoreCase))
            subParts.Add(item.TimestampText);
        if (!string.IsNullOrWhiteSpace(item.Phone) && !string.Equals(item.Name, item.Phone, StringComparison.OrdinalIgnoreCase))
            subParts.Add(item.Phone);

        var subTxt = new TextBlock
        {
            Text = string.Join(" · ", subParts),
            FontSize = 9.5,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        subTxt.SetResourceReference(TextBlock.ForegroundProperty, "NotchTextMuted");
        info.Children.Add(nameTxt);
        info.Children.Add(subTxt);
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        if (!string.IsNullOrWhiteSpace(item.Phone))
        {
            var icons = BuildContactActionIcons(item.Name, item.Phone);
            Grid.SetColumn(icons, 2);
            grid.Children.Add(icons);
        }

        card.Child = grid;
        return card;
    }

    void SetSyncButtonLoading(Button btn, RotateTransform spin, TextBlock label, bool isSyncing, ref bool stateFlag)
    {
        if (isSyncing && !stateFlag)
        {
            stateFlag = true;
            btn.IsEnabled = false;
            btn.Opacity = 0.85;
            label.Text = "Syncing...";
            if (!_headless)
            {
                spin.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(850))
                    {
                        RepeatBehavior = RepeatBehavior.Forever,
                    });
            }
        }
        else if (!isSyncing && stateFlag)
        {
            stateFlag = false;
            btn.IsEnabled = true;
            btn.Opacity = 1.0;
            label.Text = "Sync";
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            spin.Angle = 0;
        }
    }

    void BtSyncContacts_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        SetSyncButtonLoading(BtSyncContactsBtn, BtSyncContactsSpin, BtSyncContactsLabel, true, ref _syncContactsSpinning);
        BtContactsStatusText.Text = "Syncing contacts from phone...";
        _callbacks.SyncBluetoothContacts?.Invoke();
    }

    void BtSyncRecents_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        SetSyncButtonLoading(BtSyncRecentsBtn, BtSyncRecentsSpin, BtSyncRecentsLabel, true, ref _syncRecentsSpinning);
        BtRecentsStatusText.Text = "Syncing recent calls from phone...";
        _callbacks.SyncBluetoothRecents?.Invoke();
    }

    void BtPermRepair_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        BtContactsStatusText.Text = "Reconnecting with phone permissions...";
        _callbacks.RepairBluetoothPermissions?.Invoke();
    }

    void BtSubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || BtSubContacts is null || BtSubRecents is null || BtSubMessages is null || BtSubNotifications is null) return;
        BtSubContacts.Visibility = BtSubContactsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BtSubRecents.Visibility = BtSubRecentsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BtSubMessages.Visibility = BtSubMessagesBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BtSubNotifications.Visibility = BtSubNotifsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (BtSubMessagesBtn.IsChecked == true) _callbacks.AcknowledgeUnreadMessages?.Invoke();
        if (BtSubRecentsBtn.IsChecked == true) TriggerAcknowledgeMissedCalls();
        ReconcileExpandedImmediate();
    }

    void BtSyncMessages_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        SetSyncButtonLoading(BtSyncMessagesBtn, BtSyncMessagesSpin, BtSyncMessagesLabel, true, ref _syncMessagesSpinning);
        BtMessagesStatusText.Text = "Syncing phone messages...";
        _callbacks.SyncBluetoothMessages?.Invoke();
    }

    void BtMsgSend_Click(object sender, RoutedEventArgs e)
    {
        var to = BtMsgToBox.Text?.Trim() ?? "";
        var body = BtMsgBodyBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(to) || string.IsNullOrWhiteSpace(body)) return;
        PulseBounce(1.02);
        BtMsgBodyBox.Text = "";
        ExitInputFocus();
        _callbacks.SendBluetoothMessage?.Invoke(to, body);
    }

    void BtNotifsClear_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.ClearBluetoothNotifications?.Invoke();
    }

    void BtContactSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (_snapshot?.Bluetooth is not null)
        {
            var devs = (_snapshot.Bluetooth.Devices ?? []).Where(d => d.Connected).ToList();
            if (devs.Count > 0)
                UpdateBluetoothContactsList(_snapshot.Bluetooth, devs[0].Name);
        }
    }

    void BtDialNumber_Click(object sender, RoutedEventArgs e)
    {
        var raw = BtContactSearchBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(raw)) return;
        PulseBounce(1.02);
        ExitInputFocus();
        var resolved = ResolveContactOrNumber(raw);
        if (string.IsNullOrEmpty(resolved) && !raw.Any(char.IsDigit))
        {
            resolved = (_snapshot?.Bluetooth?.Contacts ?? [])
                .FirstOrDefault(c => c.Name.Contains(raw, StringComparison.OrdinalIgnoreCase))?.Phone ?? "";
        }
        var dialTarget = !string.IsNullOrEmpty(resolved) ? resolved : raw;
        _userExpanded = false;
        _callbacks.DialPhoneCall?.Invoke(dialTarget);
    }

    void RepairBluetooth_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.03);
        _callbacks.RepairBluetooth?.Invoke();
    }

    void BtHeal_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseBounce(1.03);
        (_callbacks.HealBluetooth ?? _callbacks.RepairBluetooth)?.Invoke();
    }

    void RepairWifi_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.03);
        _callbacks.RepairWifi?.Invoke();
    }

    void FullRepair_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.03);
        _callbacks.FullRepair?.Invoke();
    }

    void BtScan_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        if (_snapshot?.Bluetooth?.IsScanning == true)
            _callbacks.StopBluetoothDiscovery?.Invoke();
        else
            _callbacks.ScanBluetooth?.Invoke();
    }

    void BtSettings_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _btShowNearby = !_btShowNearby;
        _btNearbyKey = null;
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        ReconcileExpandedImmediate();
        if (_btShowNearby) _callbacks.ScanBluetooth?.Invoke();
    }

    void UpdateBluetoothPairingCard(IslandBluetoothPairingState? pair)
    {
        bool visible = pair is { IsVisible: true };
        var key = visible
            ? $"{pair!.Stage}:{pair.DeviceName}:{pair.Title}:{pair.Message}:{pair.Pin}:{pair.AllowRePair}:{pair.IsBusy}"
            : "hidden";
        if (key == _btPairingKey) return;
        _btPairingKey = key;

        if (!visible)
        {
            BtPairingCard.Visibility = Visibility.Collapsed;
            BtPairPinInput.Text = "";
            if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
                ReconcileExpandedImmediate();
            return;
        }

        BtPairingCard.Visibility = Visibility.Visible;
        BtPairTitleText.Text = pair!.Title;
        BtPairMsgText.Text = pair.Message;

        var (fgKey, bgKey, glyph) = pair.Stage switch
        {
            "Failed" => ("NotchDanger", "NotchDangerSubtle", "\uEA39"),
            "Succeeded" => ("NotchSuccess", "NotchSuccessSubtle", "\uE73E"),
            "ConfirmPinMatch" or "DisplayPin" or "ProvidePin" => ("NotchAccent", "NotchAccentSubtle", "\uE8D7"),
            "Connecting" => ("NotchSuccess", "NotchSuccessSubtle", "\uE702"),
            _ => ("NotchAccent", "NotchAccentSubtle", "\uE702"),
        };
        BtPairingCard.SetResourceReference(Border.BorderBrushProperty, fgKey);
        BtPairBadge.SetResourceReference(Border.BackgroundProperty, bgKey);
        BtPairGlyph.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        BtPairGlyph.Text = glyph;

        bool showPin = !string.IsNullOrWhiteSpace(pair.Pin) &&
                       (pair.Stage is "ConfirmPinMatch" or "DisplayPin");
        BtPairPinBox.Visibility = showPin ? Visibility.Visible : Visibility.Collapsed;
        if (showPin) BtPairPinText.Text = pair.Pin;

        bool needPinInput = pair.Stage == "ProvidePin";
        BtPairInputGrid.Visibility = needPinInput ? Visibility.Visible : Visibility.Collapsed;

        bool canApprove = pair.Stage is "RequestingPermission" or "ConfirmPinMatch" or "ProvidePin";
        BtPairApproveBtn.Visibility = canApprove ? Visibility.Visible : Visibility.Collapsed;
        BtPairApproveBtn.Content = pair.Stage switch
        {
            "ConfirmPinMatch" => string.IsNullOrEmpty(pair.Pin) ? "Confirm Pair" : "Codes Match · Pair",
            "ProvidePin" => "Submit PIN",
            _ => pair.AllowRePair ? "Allow & Connect" : "Allow & Pair",
        };
        BtPairRePairBtn.Visibility = pair.Stage == "RequestingPermission" && pair.AllowRePair
            ? Visibility.Visible
            : Visibility.Collapsed;
        BtPairCancelBtn.Content = pair.Stage is "Succeeded" or "Failed" ? "Close" : "Cancel";
        BtPairCancelBtn.Visibility = Visibility.Visible;

        if (_mode == IslandDisplayMode.Expanded && _activeTab == IslandHubTab.Bluetooth)
            ReconcileExpandedImmediate();
    }

    void BtPairApprove_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        var pin = BtPairPinInput.Text?.Trim() ?? "";
        _callbacks.RespondBluetoothPairing?.Invoke(true, pin, false);
    }

    void BtPairRePair_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.RespondBluetoothPairing?.Invoke(true, "", true);
    }

    void BtPairCancel_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.01);
        _callbacks.CancelBluetoothPairing?.Invoke();
    }

    void ExpandedBtNotifOpen_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenActiveBannerDetail();
    }

    void ExpandedBtNotifOpenBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenActiveBannerDetail();
    }

    void OpenActiveBannerDetail()
    {
        var detail = _pendingNotchBannerItem;
        _pendingNotchBannerItem = null;
        DismissExpandedBluetoothNotifBanner();
        if (detail is not null)
            OpenBluetoothDetail(detail, expandToBtTab: true);
    }

    void ExpandedBtNotifDismiss_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _pendingNotchBannerItem = null;
        DismissExpandedBluetoothNotifBanner();
    }

    void ExpandedBtNotifCopyOtp_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CopyOtpAndClose(ExpandedBtNotifCopyOtpBtn);
    }

    void OtpCopy_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CopyOtpAndClose(OtpCopyBtn);
    }

    void CopyOtpAndClose(Button targetBtn)
    {
        if (string.IsNullOrEmpty(_activeOtpCode)) return;
        _callbacks.CopyStringToPc?.Invoke(_activeOtpCode);
        PulseBounce(1.03);
        targetBtn.Content = "Copied ✓";
        var closeDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        closeDelay.Tick += (_, _) =>
        {
            closeDelay.Stop();
            DismissExpandedBluetoothNotifBanner();
            DismissOtpPopup();
        };
        closeDelay.Start();
    }

    void OtpClose_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DismissOtpPopup();
    }

    void BtDetailClose_Click(object sender, RoutedEventArgs e)
    {
        BtMessageDetailCard.Visibility = Visibility.Collapsed;
        _btActiveDetail = null;
        ReconcileExpandedImmediate();
    }

    void BtDetailCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_btActiveDetail is { Body: { Length: > 0 } text })
        {
            _callbacks.CopyStringToPc?.Invoke(text);
            BtDetailCopyBtn.Content = "Copied";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (_, _) => { t.Stop(); BtDetailCopyBtn.Content = "Copy"; };
            t.Start();
        }
    }

    void BtDetailCall_Click(object sender, RoutedEventArgs e)
    {
        if (_btActiveDetail is null) return;
        var num = ResolveContactOrNumber(_btActiveDetail.TargetRecipient);
        if (!string.IsNullOrEmpty(num))
            _callbacks.DialPhoneCall?.Invoke(num);
    }

    void BtDetailReply_Click(object sender, RoutedEventArgs e)
    {
        if (_btActiveDetail is null) return;
        var target = ResolveContactOrNumber(_btActiveDetail.TargetRecipient);
        BtSubMessagesBtn.IsChecked = true;
        BtMsgToBox.Text = string.IsNullOrEmpty(target) ? _btActiveDetail.TargetRecipient : target;
        BtMessagesStatusText.Text = !string.IsNullOrWhiteSpace(target) && !string.Equals(target, _btActiveDetail.Sender, StringComparison.OrdinalIgnoreCase)
            ? $"Messaging {_btActiveDetail.Sender} ({target})"
            : $"Messaging {BtMsgToBox.Text}";
        BtMessageDetailCard.Visibility = Visibility.Collapsed;
        ReconcileExpandedImmediate();
        BtMsgBodyBox.Focus();
    }

    void BtSendFile_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.SendBluetoothFile?.Invoke();
    }

    void IslandPluginFolder_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.OpenPluginsFolder?.Invoke();
    }

    void CompactRetryBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ResetCompactIdle();
        PulseBounce(1.04);
        if (string.Equals(CompactRetryBtn.Tag as string, "turnon_bt", StringComparison.Ordinal))
        {
            ShowBluetoothConnecting("Bluetooth");
            _callbacks.TurnOnSystemBluetooth?.Invoke();
            return;
        }
        _callbacks.RetryBluetoothConnect?.Invoke();
    }

    void BtPrevRetry_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseBounce(1.03);
        var devName = _snapshot?.Bluetooth?.LastDeviceName ?? "Device";
        BtPrevStatusText.Text = "Connecting automatically over Bluetooth…";
        BtPrevRetryLabel.Text = "Connecting…";
        BtPrevRetryBtn.IsEnabled = false;
        AnimateSpinIcon(BtPrevRetrySpin, true, ref _syncPrevRetrySpinning, 760);
        ShowBluetoothConnecting(devName);
        _callbacks.RetryBluetoothConnect?.Invoke();
    }

    void BtAutoConnectToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingBtAutoToggle) return;
        PulseBounce(1.02);
        _callbacks.ToggleBluetoothAutoConnect?.Invoke(BtAutoConnectToggle.IsChecked == true);
    }

    void BtStrictProfileToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingStrictProfile) return;
        PulseBounce(1.02);
        _callbacks.ToggleStrictBluetoothProfile?.Invoke(BtStrictProfileToggle.IsChecked == true);
    }

    void BtBlockedCancel_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseBounce(1.02);
        foreach (var b in _snapshot?.Bluetooth?.BlockedDevices ?? [])
            _dismissedBlockedKeys.Add(GetBlockedDeviceKey(b));
        if (_snapshot?.Bluetooth is not null)
            UpdateBluetoothUi(_snapshot.Bluetooth);
    }

    void BtProfileManage_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseBounce(1.02);
        _btManageProfileOpen = !_btManageProfileOpen;
        if (_snapshot?.Bluetooth is not null)
            UpdateBluetoothUi(_snapshot.Bluetooth);
    }

    public void CompactMediaBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ResetCompactIdle();
        ExpandHub(IslandHubTab.Media);
    }

    void CompactMissedCallBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ResetCompactIdle();
        TriggerAcknowledgeMissedCalls();
        ExpandHub(IslandHubTab.Bluetooth);
        BtSubRecentsBtn.IsChecked = true;
    }

    void CompactUnreadMsgBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ResetCompactIdle();
        _callbacks.AcknowledgeUnreadMessages?.Invoke();
        ExpandHub(IslandHubTab.Bluetooth);
        BtSubMessagesBtn.IsChecked = true;
    }

    void ExpandedBatteryBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseBounce(1.02);
        SelectHubTab(IslandHubTab.Bluetooth);
    }

    void ExpandedMissedCallBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseBounce(1.02);
        TriggerAcknowledgeMissedCalls();
        SelectHubTab(IslandHubTab.Bluetooth);
        BtSubRecentsBtn.IsChecked = true;
    }

    void ExpandedUnreadMsgBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PulseBounce(1.02);
        _callbacks.AcknowledgeUnreadMessages?.Invoke();
        SelectHubTab(IslandHubTab.Bluetooth);
        BtSubMessagesBtn.IsChecked = true;
    }

    void ClipTabServerToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        bool enable = ClipTabServerToggle.IsChecked == true;
        if (!enable)
        {
            _clipQrOpen = false;
            ClipQrCard.Visibility = Visibility.Collapsed;
            ReconcileExpandedImmediate();
        }
        _callbacks.ToggleClipboardEnabled?.Invoke(enable);
        PulseBounce(1.02);
    }

    void IslandClipPinToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        bool enable = IslandClipPinToggle.IsChecked == true;
        _callbacks.UpdateClipboardPin?.Invoke(enable, IslandClipPinBox.Text);
        PulseBounce(1.02);
    }

    void IslandClipPinSave_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        System.Windows.Input.Keyboard.ClearFocus();
        _callbacks.UpdateClipboardPin?.Invoke(IslandClipPinToggle.IsChecked == true, IslandClipPinBox.Text);
        PulseBounce(1.02);
    }

    void IslandClipPinRandom_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Input.Keyboard.ClearFocus();
        PulseBounce(1.02);
        _callbacks.RegenerateClipboardPin?.Invoke();
    }

    void IslandClipRevoke_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.RevokeClipboardSessions?.Invoke();
    }

    void ClipTabCopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.Toolbox is { ClipboardEndpointUrl.Length: > 0 } tb)
            _callbacks.CopyStringToPc?.Invoke(tb.ClipboardEndpointUrl);
        PulseBounce(1.02);
    }

    void ClipTabQr_Click(object sender, RoutedEventArgs e)
    {
        _clipQrOpen = !_clipQrOpen;
        bool hasQr = !string.IsNullOrWhiteSpace(_snapshot?.Toolbox?.ClipboardQrUrl ?? _snapshot?.Toolbox?.ClipboardPortalUrl);
        ClipQrCard.Visibility = _clipQrOpen && hasQr ? Visibility.Visible : Visibility.Collapsed;
        ReconcileExpandedImmediate();
        PulseBounce(1.02);
    }

    void ClipTabCopyQrUrl_Click(object sender, RoutedEventArgs e)
    {
        var qrUrl = !string.IsNullOrWhiteSpace(_snapshot?.Toolbox?.ClipboardQrUrl)
            ? _snapshot!.Toolbox!.ClipboardQrUrl
            : _snapshot?.Toolbox?.ClipboardPortalUrl;
        if (!string.IsNullOrWhiteSpace(qrUrl))
            _callbacks.CopyStringToPc?.Invoke(qrUrl);
        PulseBounce(1.02);
    }

    void ClipTabAutoCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleClipboardAutoCopy?.Invoke(ClipTabAutoCopyToggle.IsChecked == true);
    }

    void ClipTabAutoOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleClipboardAutoOpenLinks?.Invoke(ClipTabAutoOpenToggle.IsChecked == true);
    }

    void ClipTabClear_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.ClearClipboardHistory?.Invoke();
    }

    void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.02);
        _callbacks.BrowseSaveFolder?.Invoke();
    }

    void IslandVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingToolsUi) return;
        string mode = sender == IslandVisibilityOff ? "off" : "everyone";
        _callbacks.SetAirDropMode?.Invoke(mode);
        PulseBounce(1.03);
    }

    void ToggleAutoAccept_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleAutoAccept?.Invoke(IslandAutoAcceptToggle.IsChecked == true);
    }

    void ToggleOriginalMedia_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToolsUi) return;
        _callbacks.ToggleOriginalMedia?.Invoke(IslandOriginalMediaToggle.IsChecked == true);
    }

    void CopyLatestClipboard_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.03);
        _callbacks.CopyLatestClipboardToPc?.Invoke();
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.Toolbox is { SaveFolder.Length: > 0 } tb)
            _callbacks.OpenSavedFolder?.Invoke(tb.SaveFolder);
    }

    void RepairService_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.03);
        _callbacks.EnableOrRepairService?.Invoke();
    }

    void DismissAirDropNotice_Click(object sender, RoutedEventArgs e)
    {
        _airDropNoticeDismissed = true;
        AirDropInternetNoticeBanner.Visibility = Visibility.Collapsed;
        ReconcileExpandedImmediate();
        PulseBounce(1.02);
    }

    void WifiScan_Click(object sender, RoutedEventArgs e)
    {
        PulseBounce(1.03);
        _callbacks.WifiScan?.Invoke(null);
    }

    void WifiMasterSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingWifiToggle) return;
        bool on = WifiMasterSwitch.IsChecked == true;
        BeginSwitchLoadingGuard(isBt: false, on);
        PulseBounce(1.02);
        _callbacks.ToggleSystemWifiRadio?.Invoke(on);
    }

    void WifiDisconnect_Click(object sender, RoutedEventArgs e)
    {
        _wifiPendingJoinSsid = null;
        _callbacks.WifiDisconnect?.Invoke();
        PulseBounce(1.02);
    }

    void WifiHiddenToggle_Click(object sender, RoutedEventArgs e)
    {
        _wifiHiddenOpen = !_wifiHiddenOpen;
        WifiHiddenForm.Visibility = _wifiHiddenOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_wifiHiddenOpen)
        {
            if (!_headless && _hwnd != IntPtr.Zero) IslandNative.SetFocusable(_hwnd, true);
            WifiHiddenSsidBox.Focus();
        }
        else
        {
            ExitInputFocus();
        }
        ReconcileExpandedImmediate();
    }

    void WifiHiddenCancel_Click(object sender, RoutedEventArgs e)
    {
        _wifiHiddenOpen = false;
        WifiHiddenForm.Visibility = Visibility.Collapsed;
        WifiHiddenSsidBox.Clear();
        WifiHiddenPassBox.Clear();
        WifiHiddenPassPlain.Clear();
        ExitInputFocus();
        ReconcileExpandedImmediate();
    }

    void WifiHiddenPass_Changed(object sender, RoutedEventArgs e)
    {
        var cur = WifiHiddenPassBox.Password;
        WifiHiddenPassHint.Visibility = string.IsNullOrEmpty(cur) ? Visibility.Visible : Visibility.Collapsed;
        if (_syncingHiddenPwd) return;
        _syncingHiddenPwd = true;
        WifiHiddenPassPlain.Text = cur;
        _syncingHiddenPwd = false;
    }

    void WifiHiddenPassPlain_Changed(object sender, TextChangedEventArgs e)
    {
        var cur = WifiHiddenPassPlain.Text;
        WifiHiddenPassHint.Visibility = string.IsNullOrEmpty(cur) ? Visibility.Visible : Visibility.Collapsed;
        if (_syncingHiddenPwd) return;
        _syncingHiddenPwd = true;
        WifiHiddenPassBox.Password = cur;
        _syncingHiddenPwd = false;
    }

    void WifiHiddenReveal_Click(object sender, RoutedEventArgs e)
    {
        _hiddenPwdRevealed = !_hiddenPwdRevealed;
        if (_hiddenPwdRevealed)
        {
            WifiHiddenPassPlain.Text = WifiHiddenPassBox.Password;
            WifiHiddenPassBox.Visibility = Visibility.Collapsed;
            WifiHiddenPassPlain.Visibility = Visibility.Visible;
            WifiHiddenPassPlain.Focus();
            WifiHiddenPassPlain.CaretIndex = WifiHiddenPassPlain.Text.Length;
        }
        else
        {
            WifiHiddenPassBox.Password = WifiHiddenPassPlain.Text;
            WifiHiddenPassPlain.Visibility = Visibility.Collapsed;
            WifiHiddenPassBox.Visibility = Visibility.Visible;
            WifiHiddenPassBox.Focus();
        }
    }

    void WifiHiddenJoin_Click(object sender, RoutedEventArgs e) => SubmitHiddenWifi();

    void WifiHiddenBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SubmitHiddenWifi();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            WifiHiddenCancel_Click(sender, e);
            e.Handled = true;
        }
    }

    void SubmitHiddenWifi()
    {
        var ssid = WifiHiddenSsidBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(ssid))
        {
            WifiHiddenSsidBox.Focus();
            return;
        }
        string rawPwd = _hiddenPwdRevealed ? WifiHiddenPassPlain.Text : WifiHiddenPassBox.Password;
        string? pass = string.IsNullOrEmpty(rawPwd) ? null : rawPwd;
        bool auto = WifiHiddenAutoCheck.IsChecked == true;
        _wifiHiddenOpen = false;
        _wifiPendingJoinSsid = ssid;
        WifiHiddenForm.Visibility = Visibility.Collapsed;
        WifiHiddenSsidBox.Clear();
        WifiHiddenPassBox.Clear();
        WifiHiddenPassPlain.Clear();
        ExitInputFocus();
        if (_snapshot?.Wifi is not null) ApplyWifiSnapshot(_snapshot.Wifi);
        _callbacks.WifiConnect?.Invoke(ssid, pass, auto, true);
        ReconcileExpandedImmediate();
    }

    void Input_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_headless && _hwnd != IntPtr.Zero)
            IslandNative.SetFocusable(_hwnd, true);
        if (sender is UIElement el && !el.IsKeyboardFocused)
            el.Focus();
    }

    void Input_GotFocus(object sender, RoutedEventArgs e)
    {
        _editingInput = true;
        _hoverCollapseTimer?.Stop();
        if (!_headless && _hwnd != IntPtr.Zero)
            IslandNative.SetFocusable(_hwnd, true);
    }

    void Input_LostFocus(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (Keyboard.FocusedElement is TextBox or PasswordBox) return;
            _editingInput = false;
            if (!_headless && _hwnd != IntPtr.Zero)
                IslandNative.SetFocusable(_hwnd, false);
            if (_userExpanded && !Island.IsMouseOver)
            {
                _hoverCollapseTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
                _hoverCollapseTimer.Tick -= OnHoverCollapseTick;
                _hoverCollapseTimer.Tick += OnHoverCollapseTick;
                _hoverCollapseTimer.Start();
            }
        }), DispatcherPriority.Input);
    }

    void ExitInputFocus()
    {
        _editingInput = false;
        if (!_headless && _hwnd != IntPtr.Zero)
            IslandNative.SetFocusable(_hwnd, false);
    }

    void ExpandedPeer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string peerId })
        {
            _userExpanded = false;
            ExitInputFocus();
            ReconcileMode(pulseOnChange: false);
            _callbacks.QuickSendToPeer?.Invoke(peerId);
        }
    }

    void ExpandedPeer_Drop(object sender, DragEventArgs e)
    {
        _draggingOver = false;
        e.Handled = true;
        if (sender is FrameworkElement { Tag: string peerId } &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            PulseBounce(1.05);
            _callbacks.DropFilesOnPeer?.Invoke(peerId, files);
        }
        ReconcileMode(pulseOnChange: false);
    }

    void OfferAccept_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.ActiveOffer is { } offer) _callbacks.AcceptOffer?.Invoke(offer.Id);
    }

    void OfferDecline_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.ActiveOffer is { } offer) _callbacks.DeclineOffer?.Invoke(offer.Id);
    }

    void OfferOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.ActiveOffer is { SavedFolder.Length: > 0 } offer)
        {
            _completedOfferDismissedId = offer.Id;
            _callbacks.OpenSavedFolder?.Invoke(offer.SavedFolder);
            ReconcileMode(pulseOnChange: false);
        }
    }

    void OfferDismiss_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.ActiveOffer is { } offer)
        {
            _completedOfferDismissedId = offer.Id;
            _callbacks.DismissOffer?.Invoke(offer.Id);
            ReconcileMode(pulseOnChange: false);
        }
    }

    void ClipOpenLink_Click(object sender, RoutedEventArgs e)
    {
        if (_clipboardNotice?.Url is { } url) _callbacks.OpenUrl?.Invoke(url);
        _clipboardNotice = null;
        ReconcileMode(pulseOnChange: false);
    }

    void OpenClipboard_Click(object sender, RoutedEventArgs e)
    {
        _clipboardNotice = null;
        ExpandHub(IslandHubTab.Clipboard);
    }

    void Cleanup()
    {
        if (_rendering)
        {
            _rendering = false;
            CompositionTarget.Rendering -= OnRenderingFrame;
        }
        _nearbyScanTimer?.Stop();
        SetNearbyScanAnimation(false);
        SetWifiScanAnimation(false);
        SetHeroPulseAnimation(false);
        SetRadarPulseAnimation(false);
        SetEqBarsAnimation(false);
        SetOfferWaveAnimation(false);
        _yieldTimer?.Stop();
        _hoverCollapseTimer?.Stop();
        _toastTimer?.Stop();
        _clipboardTimer?.Stop();
        _offerDoneTimer?.Stop();
        _serviceBannerTimer?.Stop();
        _incomingCallRinging = false;
        if (!_headless) AirDropSoundPlayer.StopIncomingCallTune();
        if (!_headless) SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }
}
