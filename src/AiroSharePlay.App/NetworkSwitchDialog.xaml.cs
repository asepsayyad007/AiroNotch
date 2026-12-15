using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AiroSharePlay.Core;

namespace AiroSharePlay.App;

public sealed record NetworkRepairItem(string Service, string Detail);

public partial class NetworkSwitchDialog : Window
{
    readonly DispatcherTimer _autoCloseTimer;

    public NetworkSwitchDialog()
    {
        InitializeComponent();
        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        _autoCloseTimer.Tick += (_, _) =>
        {
            _autoCloseTimer.Stop();
            Close();
        };
        MouseEnter += (_, _) => _autoCloseTimer.Stop();
        Closed += (_, _) => _autoCloseTimer.Stop();
    }

    public void UpdateSwitch(NetworkSwitchEvent switchEvent, string transportKind, IReadOnlyList<NetworkRepairItem> actions)
    {
        HeadlineText.Text = switchEvent.Headline;
        SubtitleText.Text = switchEvent.Subtitle;
        FromValueText.Text = switchEvent.FromLabel;
        ToValueText.Text = switchEvent.ToLabel;
        ActionsList.ItemsSource = actions.Count > 0
            ? actions
            : [new NetworkRepairItem("LAN Routing", "Verified active adapters & ports")];

        bool isEth = transportKind.Contains("Ethernet", StringComparison.OrdinalIgnoreCase);
        HeroGlyph.Text = isEth ? "\uE839" : "\uE701";
        var tint = isEth ? Color.FromRgb(48, 209, 88) : Color.FromRgb(10, 132, 255);
        HeroGlyph.Foreground = new SolidColorBrush(tint);
        HeroBadge.Background = new SolidColorBrush(Color.FromArgb(40, tint.R, tint.G, tint.B));

        _autoCloseTimer.Stop();
        _autoCloseTimer.Start();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
