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
    sealed record CompactServiceNotice(string Label, BrandIconKind Kind, string ToneKey, bool IsTurnOn, string? GlyphChar = null);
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
    bool _compactMediaVisible;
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
    readonly List<(string Id, Border SwatchBorder)> _themeSwatchBorders = [];

    public IslandDisplayMode CurrentMode => _mode;
    public double CurrentNotchWidth => Island.Width;
    public double CurrentNotchHeight => Island.Height;
    public string CompactRightLabel => CompactRightText.Text;
    public string CompactTitleLabel => CompactTitleText.Text;
    public bool IsCompactTitleVisible => CompactTitleText.Visibility == Visibility.Visible;
    public BrandIconKind CompactPrimaryBrand => CompactBrandIcon.Kind;
    public bool IsCompactMediaButtonVisible => CompactMediaBtn.Visibility == Visibility.Visible;
    public bool IsCompactBannerGlyphVisible => CompactBannerGlyph.Visibility == Visibility.Visible;
    public bool IsAirDropNoticeVisible => AirDropInternetNoticeBanner.Visibility == Visibility.Visible;
    public bool IsInternetDotGreen => TryFindResource("NotchSuccess") is Brush ok && Equals(CompactRightDot.Fill, ok);
    public string ActiveThemeId => _activeThemeId;
    public Geometry? CurrentShapeGeometry => IslandShape.Data;
    public bool IsTucked => _tucked;
    public bool IsIdleFaded => _idleFaded;
    public double CompactIslandOpacity => Island.Opacity;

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
        if (_tucked && (snapshot.SendActive || snapshot.ActiveOffer is { IsPendingDecision: true }))
            UntuckIsland(expandHub: false);
        ApplySnapshotToUi(snapshot);
        ReconcileMode(pulseOnChange: false);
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
        if (!wasExpanded)
            _callbacks.OnHubOpened?.Invoke();
    }

    public void CollapseHub()
    {
        _userExpanded = false;
        _expandFgHwnd = IntPtr.Zero;
        ExitInputFocus();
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
        TabBodyClipboard.Visibility = tab == IslandHubTab.Clipboard ? Visibility.Visible : Visibility.Collapsed;
        TabBodyMirror.Visibility = tab == IslandHubTab.Mirror ? Visibility.Visible : Visibility.Collapsed;
        TabBodyMedia.Visibility = tab == IslandHubTab.Media ? Visibility.Visible : Visibility.Collapsed;
        TabBodyTools.Visibility = tab == IslandHubTab.Tools ? Visibility.Visible : Visibility.Collapsed;
        TabBodyAbout.Visibility = tab == IslandHubTab.About ? Visibility.Visible : Visibility.Collapsed;
        if (tab != IslandHubTab.Wifi)
            ExitInputFocus();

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
        CompactIdleLeft.Visibility = Visibility.Visible;
        CompactRightText.Visibility = Visibility.Visible;
        SetEqBarsAnimation(showMediaIcon);
        if (mediaStateChanged && _mode == IslandDisplayMode.Compact)
            PulseBounce(1.028);

        if (MediaTabTitle is not null && MediaTabSubtitle is not null && MediaTabPlayGlyph is not null)
        {
            if (s.ActiveMedia is { IsPlaying: true } activeMedia && !string.IsNullOrWhiteSpace(activeMedia.Title))
            {
                MediaTabTitle.Text = activeMedia.Title;
                MediaTabSubtitle.Text = string.IsNullOrWhiteSpace(activeMedia.AppName)
                    ? "Playing now"
                    : $"Playing via {activeMedia.AppName}";
                MediaTabPlayGlyph.Text = "\uE769";
            }
            else
            {
                MediaTabTitle.Text = "Nothing playing";
                MediaTabSubtitle.Text = "Play music or video in any player";
                MediaTabPlayGlyph.Text = "\uE768";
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
                IslandSaveFolderText.Text = string.IsNullOrWhiteSpace(tb.SaveFolder)
                    ? "Downloads\\AiroSharePlay"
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
        IslandDisplayMode.Expanded => MeasureExpandedSize(),
        _ => MeasureCompactSize(),
    };

    (double Width, double Height) MeasureCompactSize()
    {
        if (PanelCompact is null) return (136, 34);
        PanelCompact.InvalidateMeasure();
        PanelCompact.UpdateLayout();
        PanelCompact.Measure(new Size(460, 34));
        double w = Math.Clamp(Math.Ceiling(PanelCompact.DesiredSize.Width), 104, 440);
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
        if (_compactServiceNotice is null) return;
        _compactServiceNotice = null;
        if (_snapshot is not null) ApplySnapshotToUi(_snapshot);
        AnimateCompactTransition(isTurnOn: false);
        ReconcileMode(pulseOnChange: false);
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
        const double expandedWidth = 548;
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
            TuckIsland();
            return true;
        }
        if (_mode == IslandDisplayMode.Compact && dy >= 12)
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
        if (_mode == IslandDisplayMode.Compact)
        {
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
            if (_mode == IslandDisplayMode.Compact)
                ReconcileMode(pulseOnChange: false);
        }
    }

    void HubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _syncingTabUi) return;
        var tab = sender == HubTabWifi ? IslandHubTab.Wifi
            : sender == HubTabClipboard ? IslandHubTab.Clipboard
            : sender == HubTabMedia ? IslandHubTab.Media
            : sender == HubTabMirror ? IslandHubTab.Mirror
            : sender == HubTabTools ? IslandHubTab.Tools
            : IslandHubTab.Drop;
        SelectHubTab(tab);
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

    public void CompactMediaBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ResetCompactIdle();
        ExpandHub(IslandHubTab.Media);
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
        if (!_headless) SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }
}
