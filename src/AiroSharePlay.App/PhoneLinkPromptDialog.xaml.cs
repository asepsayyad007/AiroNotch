using System.Windows;
using AiroSharePlay.Core;

namespace AiroSharePlay.App;

public partial class PhoneLinkPromptDialog : Window
{
    readonly Func<Task<(bool Success, string Message)>> _onConfirm;
    readonly Action _onDismiss;
    bool _busy;

    public PhoneLinkPromptDialog(
        PhoneLinkStatus status,
        Func<Task<(bool Success, string Message)>> onConfirm,
        Action onDismiss)
    {
        InitializeComponent();
        _onConfirm = onConfirm;
        _onDismiss = onDismiss;

        if (status.IsRunning && status.RunningProcesses.Length > 0)
        {
            DetailText.Text =
                $"Microsoft Phone Link ({string.Join(", ", status.RunningProcesses)}) is currently running and locks the Windows Bluetooth / ANCS link. " +
                "Removing it completely frees Bluetooth for AiroNotch calling, notifications, and Quick Share.";
        }
    }

    async void Yes_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        RemoveBtn.IsEnabled = false;
        SkipBtn.IsEnabled = false;
        StatusText.Text = "Stopping Phone Link processes and removing package...";
        StatusText.Visibility = Visibility.Visible;

        var (ok, msg) = await _onConfirm();
        StatusText.Text = msg;
        await Task.Delay(ok ? 900 : 1800);
        Close();
    }

    void No_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _onDismiss();
        Close();
    }
}
