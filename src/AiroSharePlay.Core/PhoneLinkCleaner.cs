using System.Diagnostics;
using System.Text;

namespace AiroSharePlay.Core;

public sealed record PhoneLinkStatus(bool IsInstalled, bool IsRunning, string[] RunningProcesses)
{
    public bool NeedsAttention => IsInstalled || IsRunning;
}

/// <summary>
/// Detects and completely removes Microsoft Phone Link (Microsoft.YourPhone) and its
/// background processes so Windows Bluetooth / ANCS / Quick Share links are not hijacked.
/// </summary>
public static class PhoneLinkCleaner
{
    static readonly string[] RelatedProcessNames =
    [
        "PhoneExperienceHost",
        "YourPhone",
        "PhoneLink",
        "CrossDeviceService",
        "CrossDeviceResume",
    ];

    public static async Task<PhoneLinkStatus> DetectAsync(CancellationToken ct = default)
    {
        var running = GetRunningProcessNames();
        bool installed = false;
        try
        {
            var output = await RunPowerShellAsync(
                "if (Get-AppxPackage -Name 'Microsoft.YourPhone' -ErrorAction SilentlyContinue) { 'INSTALLED' }",
                ct).ConfigureAwait(false);
            installed = output.Contains("INSTALLED", StringComparison.OrdinalIgnoreCase);
        }
        catch { }

        return new PhoneLinkStatus(installed, running.Length > 0, running);
    }

    public static async Task<(bool Success, string Message)> RemoveCompletelyAsync(CancellationToken ct = default)
    {
        KillRelatedProcesses();

        const string script = """
$ErrorActionPreference = 'SilentlyContinue'
$procs = @('PhoneExperienceHost', 'YourPhone', 'PhoneLink', 'CrossDeviceService', 'CrossDeviceResume')
foreach ($p in $procs) {
    Get-Process -Name $p | Stop-Process -Force
}

$runPaths = @(
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
)
foreach ($rp in $runPaths) {
    if (Test-Path $rp) {
        $props = (Get-Item $rp).Property
        foreach ($name in $props) {
            if ($name -match 'YourPhone|PhoneLink|PhoneExperience') {
                Remove-ItemProperty -Path $rp -Name $name -Force
            }
        }
    }
}

Get-AppxPackage -Name 'Microsoft.YourPhone' | Remove-AppxPackage
Get-AppxPackage -AllUsers -Name 'Microsoft.YourPhone' | Remove-AppxPackage -AllUsers

foreach ($p in $procs) {
    Get-Process -Name $p | Stop-Process -Force
}

$still = Get-AppxPackage -Name 'Microsoft.YourPhone'
if ($null -eq $still) { 'REMOVED_OK' } else { 'PARTIAL' }
""";

        try
        {
            var res = await RunPowerShellAsync(script, ct).ConfigureAwait(false);
            KillRelatedProcesses();
            bool ok = res.Contains("REMOVED_OK", StringComparison.OrdinalIgnoreCase);
            return ok
                ? (true, "Microsoft Phone Link and all related processes were completely removed.")
                : (true, "Phone Link processes stopped and package removal requested.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not remove Phone Link: {ex.Message}");
        }
    }

    static string[] GetRunningProcessNames()
    {
        var found = new List<string>();
        foreach (var name in RelatedProcessNames)
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0)
                    found.Add(name);
            }
            catch { }
        }
        return found.ToArray();
    }

    static void KillRelatedProcesses()
    {
        foreach (var name in RelatedProcessNames)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    try { proc.Dispose(); } catch { }
                }
            }
            catch { }
        }
    }

    static async Task<string> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);

        using var proc = Process.Start(psi);
        if (proc is null) return "";
        var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return stdout;
    }
}
