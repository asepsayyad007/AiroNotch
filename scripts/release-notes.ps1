param(
    [string]$Version = '',
    [string]$OutFile = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
}
$tag = if ($Version.StartsWith('v')) { $Version } else { "v$Version" }
if ([string]::IsNullOrWhiteSpace($OutFile)) {
    $OutFile = Join-Path $root 'release\RELEASE_NOTES.md'
}

$changelog = (Get-Content -LiteralPath (Join-Path $root 'CHANGELOG.md') -Raw -Encoding UTF8).Replace("`r`n", "`n")
$escaped = [regex]::Escape($tag)
$m = [regex]::Match($changelog, "(?ms)^## $escaped\s*\n(.*?)(?=^## v|\z)")
$section = if ($m.Success) { $m.Groups[1].Value.Trim() } else { "Stable release $tag of **AiroNotch**." }

$sumPath = Join-Path $root 'release\SHA256SUMS.txt'
$sums = if (Test-Path $sumPath) { (Get-Content -LiteralPath $sumPath -Raw).Trim() } else { "(Run scripts/package.ps1 to generate checksums)" }

$notes = @'
# AiroNotch __TAG__

**Dynamic Notch Hub for Windows 10 & 11** — Native Apple AirDrop (`AWDL`), Google Quick Share, Bluetooth Phone Hub (`HFP` Calls, `Recents`, `Contacts`, `SMS/ANCS`, `OTP Extractor`, Live Battery & Phone Media), AirPlay & Chromecast Mirroring, Built-In Wi-Fi Manager, and PIN-Protected Mobile PWA Clipboard.

## What's New in __TAG__
__SECTION__

## Feature Showcase
| Nearby Drop (AirDrop &amp; Quick Share) | Bluetooth Phone Hub (Calls, Messages &amp; Live Alerts) |
| :---: | :---: |
| ![AirDrop &amp; Quick Share](https://raw.githubusercontent.com/asepsayyad007/AiroNotch/__TAG__/docs/media/airdrop-feature.gif) | ![Bluetooth Phone Hub](https://raw.githubusercontent.com/asepsayyad007/AiroNotch/__TAG__/docs/media/bluetooth-calls-messages-notifications.gif) |

| Wireless Screen Mirroring (AirPlay &amp; Cast) | Unified Music &amp; Notch Controls |
| :---: | :---: |
| ![AirPlay Mirroring](https://raw.githubusercontent.com/asepsayyad007/AiroNotch/__TAG__/docs/media/airplay-mirroring.gif) | ![Music Controls](https://raw.githubusercontent.com/asepsayyad007/AiroNotch/__TAG__/docs/media/music-controls.gif) |

## Quick Start
1. **Install or Run Portable:** Launch `AiroNotch-Setup-__TAG__-win-x64.exe` *(recommended)* or `AiroNotch-Portable-__TAG__-win-x64.exe`.
2. **Bluetooth Phone Hub & Media:** Connect your **iPhone** or **Android** via the **Bluetooth** tab for live battery, `Recents`, `Contacts`, `Messages`, OTP popups, and **Media** (`AMS` / `Phone Audio`).
3. **Nearby Drop (`AirDrop` / `Quick Share`):** Pick one active mode in the Notch; set AirDrop to **Everyone for 10 Minutes** on iPhone/Mac (or Quick Share on Android), then drag & drop or share files directly.
4. **Wireless Display (`AirPlay` / `Chromecast`):** Keep both devices on the same LAN and cast from Control Center (iOS/macOS) or Google Cast (Android).
5. **PWA Clipboard & Shortcuts:** Toggle the Clipboard Server **On**, optionally set a 1-time **PIN** in Settings, and scan the QR code from your phone.

## Downloads
| Package | Recommended For | What's Inside |
| :--- | :--- | :--- |
| `AiroNotch-Setup-__TAG__-win-x64.exe` | **Most users** *(Full Install)* | Full installer with background radio service, signed Wi-Fi proxy & TAP bridge drivers, Windows Firewall rules, Start Menu/Desktop shortcuts, `shortcuts\`, `docs\`, and clean uninstaller. |
| `AiroNotch-Portable-__TAG__-win-x64.exe` | **Zero-install portable run** | Single self-extracting executable containing the complete app, Rust radio engines, Apple-signed `.shortcut` files, and guides. |
| `AiroNotch-__TAG__-win-x64.zip` | **Manual extraction** | Full standalone archive alongside `shortcuts\`, `docs\`, `README.md`, and `CHANGELOG.md`. |

## Verify Checksums (PowerShell)
```powershell
Get-FileHash .\AiroNotch-Setup-__TAG__-win-x64.exe -Algorithm SHA256
# Compare with SHA256SUMS.txt below:
```

```text
__SUMS__
```

---
*Full changelog: [CHANGELOG.md](https://github.com/asepsayyad007/AiroNotch/blob/__TAG__/CHANGELOG.md) · Documentation: [README.md](https://github.com/asepsayyad007/AiroNotch/blob/__TAG__/README.md)*
'@.Replace('__TAG__', $tag).Replace('__SECTION__', $section).Replace('__SUMS__', $sums)

$dir = Split-Path -Parent $OutFile
if (-not [string]::IsNullOrWhiteSpace($dir)) {
    New-Item -ItemType Directory -Force $dir | Out-Null
}
Set-Content -LiteralPath $OutFile -Value $notes -Encoding UTF8
Write-Host "Generated $OutFile"
