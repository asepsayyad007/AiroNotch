param([string]$Target = $PSScriptRoot)
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $p = Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Target `"$Target`"" -Wait -PassThru
    exit $p.ExitCode
}

Get-Process -Name 'AiroNotch','AiroNotchService','AiroSharePlay','AiroSharePlayService','aironotch-airdrop','aironotch-quickshare','airoshareplay-airdrop','airoshareplay-quickshare' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

foreach ($rule in @('AiroNotch AirPlay TCP', 'AiroNotch AirPlay UDP', 'AiroNotch Quick Share TCP', 'AiroNotch Quick Share', 'AiroSharePlay AirPlay TCP', 'AiroSharePlay AirPlay UDP', 'AiroSharePlay Quick Share TCP', 'AiroSharePlay Quick Share')) {
    Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
}

foreach ($lnk in @(
    (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\AiroNotch.lnk'),
    (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'AiroNotch.lnk'),
    (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\AiroSharePlay.lnk'),
    (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'AiroSharePlay.lnk')
)) {
    if (Test-Path $lnk) { Remove-Item -LiteralPath $lnk -Force -ErrorAction SilentlyContinue }
}

Remove-Item -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AiroNotch' -Force -ErrorAction SilentlyContinue
Remove-Item -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\AiroSharePlay' -Force -ErrorAction SilentlyContinue

# Remove Target cleanly in a detached cmd after this script exits
$cmd = "timeout /t 1 /nobreak >nul & rmdir /s /q `"$Target`""
Start-Process cmd.exe -WindowStyle Hidden -ArgumentList "/c $cmd"
