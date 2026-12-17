using System.Windows;
using System.Windows.Media;

namespace AiroSharePlay.App;

public partial class ServiceSetupWindow : Window
{
    readonly bool _needsInstallOrRepair;
    bool _busy;

    public ServiceSetupWindow(bool needsInstallOrRepair)
    {
        InitializeComponent();
        _needsInstallOrRepair = needsInstallOrRepair;
        if (!needsInstallOrRepair)
        {
            HeaderTitle.Text = "Enabling AirDrop Services";
            StatusText.Text = "Connecting to AirDrop background service...";
        }
        Loaded += async (_, _) => await RunSetupSequenceAsync();
    }

    async Task RunSetupSequenceAsync()
    {
        if (_busy || Application.Current is not App app) return;
        _busy = true;
        RetryBtn.Visibility = Visibility.Collapsed;
        LaterBtn.IsEnabled = true;
        SetupProgress.Visibility = Visibility.Visible;
        SetupProgress.IsIndeterminate = true;

        try
        {
            bool ok = true;
            if (_needsInstallOrRepair || !app.ServiceConnected && !app.IsServiceRegisteredInScm())
            {
                HeaderTitle.Text = "Installing AirDrop Services";
                StatusText.Text = "Installing & enabling AirDrop service (approve the Windows admin prompt)...";
                StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
                await Task.Delay(320);

                bool wasTop = Topmost;
                Topmost = false;
                try
                {
                    ok = await app.InstallOrRepairServiceAsync();
                }
                finally
                {
                    Topmost = wasTop;
                }
            }
            else
            {
                HeaderTitle.Text = "Enabling AirDrop Services";
                StatusText.Text = "Starting AirDrop background service...";
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(4);
                while (!app.ServiceConnected && DateTime.UtcNow < deadline)
                    await Task.Delay(150);
                ok = app.ServiceConnected;
            }

            if (ok)
            {
                HeaderTitle.Text = "AirDrop Services Enabled";
                StatusText.Text = "AirDrop service, virtual adapter, and firewall rules are ready.";
                StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58));
                BadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x2C, 0x30, 0xD1, 0x58));
                BadgeIcon.Foreground = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58));
                SetupProgress.IsIndeterminate = false;
                SetupProgress.Maximum = 100;
                SetupProgress.Value = 100;
                SetupProgress.Foreground = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58));
                LaterBtn.Content = "Done";
                await Task.Delay(1400);
                Close();
            }
            else
            {
                int code = app.LastServiceInstallExitCode;
                HeaderTitle.Text = "AirDrop Setup Incomplete";
                StatusText.Text = code is 1223 or 0
                    ? "Administrator permission is required to install and enable AirDrop services."
                    : $"AirDrop service setup failed (code {code}). Click Install & Enable and approve the admin prompt.";
                StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A));
                BadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0x45, 0x3A));
                BadgeIcon.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A));
                SetupProgress.Visibility = Visibility.Collapsed;
                RetryBtn.Visibility = Visibility.Visible;
                LaterBtn.Content = "Continue Without AirDrop";
            }
        }
        finally
        {
            _busy = false;
        }
    }

    async void Retry_Click(object sender, RoutedEventArgs e)
    {
        await RunSetupSequenceAsync();
    }

    void Later_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
