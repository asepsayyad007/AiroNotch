<p align="center">
  <img src="src/AiroSharePlay.App/Assets/aironotch.svg" width="104" height="104" alt="AiroNotch Logo">
</p>

<h1 align="center">AiroNotch</h1>

<p align="center">
  <strong>Dynamic Notch Hub for Windows 10 &amp; 11 — AirDrop, Quick Share, Bluetooth Phone Hub, AirPlay, Chromecast, Wi-Fi &amp; PWA Clipboard</strong>
</p>

<p align="center">
  A fast, self-contained <code>.NET 8</code> + <code>Rust</code> desktop notch for Windows combining native Apple AirDrop (AWDL), Google Quick Share, a built-in Bluetooth Phone Hub (calls, contacts, recents, messages, notifications, OTP extractor, battery &amp; mobile media), AirPlay &amp; Chromecast mirroring, a Wi-Fi Manager, and a PIN-locked mobile PWA clipboard into one floating island.
</p>

<p align="center">
  <a href="https://github.com/asepsayyad007/AiroNotch/releases/latest">
    <img src="https://img.shields.io/github/v/release/asepsayyad007/AiroNotch?style=for-the-badge&color=0072FF" alt="Latest Release">
  </a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0078D4?style=for-the-badge&logo=windows" alt="Windows 10/11 x64">
  <img src="https://img.shields.io/badge/Stack-.NET%208%20%2B%20Rust-111827?style=for-the-badge" alt=".NET 8 + Rust">
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-GPL--3.0-22C55E?style=for-the-badge" alt="License GPL-3.0">
  </a>
</p>

<p align="center">
  <a href="https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Setup-win-x64.exe">
    <img src="https://img.shields.io/badge/Download%20Installer-Latest%20(.exe)-0072FF?style=for-the-badge&logo=windows" alt="Download Latest Installer">
  </a>
  <a href="https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Portable-win-x64.exe">
    <img src="https://img.shields.io/badge/Download%20Portable-Latest%20(.exe)-111827?style=for-the-badge&logo=windows" alt="Download Latest Portable">
  </a>
  <a href="https://github.com/asepsayyad007/AiroNotch/releases/latest">
    <img src="https://img.shields.io/badge/All%20Releases-Changelog-22C55E?style=for-the-badge&logo=github" alt="All Releases">
  </a>
</p>

---

## Overview

**AiroNotch** lives quietly at the top-center of your screen as a spring-animated Dynamic Notch. Click or drag down to expand the hub; drag up or enable auto-hide to tuck it away when idle. Every wireless feature runs locally on your LAN with zero cloud relays.

| Module | What It Does | Protocol / Engine |
| :--- | :--- | :--- |
| **Nearby Drop** | Bidirectional file, photo &amp; link transfers with iPhone, iPad, Mac &amp; Android | Native Rust AirDrop (`AWDL`) + Google Quick Share |
| **Bluetooth Phone Hub** | In-app pairing, HFP calls, Recents &amp; Contacts, SMS/Notifications, OTP popup &amp; Phone Battery | WinRT BLE (`ANCS`/`AMS`) + `HFP 1.7` + `PBAP`/`MAP` + `cfgmgr32` |
| **Wireless Display** | Low-latency screen mirroring &amp; audio casting from iOS/macOS or Android | AirPlay (`WebGL2` / `WebCodecs` + `AAC-ELD`/`ALAC`) &amp; CastV2 |
| **Wi-Fi Manager** | Scan, connect, forget &amp; auto-repair Wi-Fi ↔ Ethernet switches | DPAPI Credential Vault + Windows/Service Radio Coordinator |
| **Media &amp; Phone Audio** | Unified PC &amp; Phone playback controls (`Auto \| PC \| Phone`) + Bluetooth speaker sink | Windows `SMTC` + Apple `AMS` (`BLE`) + `AudioPlaybackConnection` |
| **PWA Clipboard** | Sync text, links, photos &amp; files with any phone browser or Apple Shortcut | Local HTTP + `mDNS (.local)` + 1-Time PIN Lock (`HttpOnly`) |

---

## Download & Installation

> [!TIP]
> **1-Click Latest Download:** Get the **[Windows Setup Installer (`AiroNotch-Setup-win-x64.exe`)](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Setup-win-x64.exe)** *(always points to the latest release)* or browse release notes on the **[Latest Release Page](https://github.com/asepsayyad007/AiroNotch/releases/latest)**.

| Package | 1-Click Latest Download | Best For | Details |
| :--- | :--- | :--- | :--- |
| **Setup Installer (`.exe`)** *(Recommended)* | [**Download Installer**](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Setup-win-x64.exe) | Everyday desktop use | Installs the app, registers the background radio service, trusts the user-mode Wi-Fi proxy &amp; TAP bridge drivers, configures Windows Firewall rules, and bundles `shortcuts/` + `docs/`. |
| **Portable Single EXE (`.exe`)** | [**Download Portable**](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Portable-win-x64.exe) | Zero-install testing | Runs standalone immediately for Quick Share, AirPlay, Chromecast &amp; Clipboard; prompts once (UAC) when enabling the AirDrop radio service. |
| **Standalone ZIP (`.zip`)** | [**Download ZIP**](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-win-x64.zip) | Manual deployment | Full portable directory alongside `shortcuts/`, `docs/`, `README.md`, and [`SHA256SUMS.txt`](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/SHA256SUMS.txt). |

<details>
<summary>Verify Download Checksum (PowerShell)</summary>

```powershell
Get-FileHash .\AiroNotch-Setup-win-x64.exe -Algorithm SHA256
# Compare with SHA256SUMS.txt from the latest release
```

</details>

---

## Core Capabilities

### 1. Dynamic Notch Experience
- **Spring-Physics Island:** Smooth 60+ FPS spring transitions between **Hidden**, **Relaxed**, and **Expanded** hub states, with click-to-expand, drag-up-to-hide, cursor-yield pass-through, and optional idle fade/auto-hide.
- **6 Curated Themes:** Switch live between `Obsidian`, `Midnight`, `Aurora`, `Ocean`, `Sunset`, and `FrostLight`.
- **Live Status &amp; Dynamic Badges:** Displays active service status, independent internet connectivity indicator (`Green` / `Red`), live connected phone battery badge, dynamic unread message &amp; missed call pills (auto-cleared once viewed), 12h/24h clock, and compact **Media** EQ badge.

### 2. Bluetooth Phone Hub & Phone Media (iOS & Android)
- **In-App Pairing & Real-Time Discovery:** Pair and grant permissions in-app without leaving to Windows Settings, backed by live BLE RSSI & AEP filtering and connect/disconnect notch popups.
- **Direct Calling, Recents & Contacts:** Persistent `HFP 1.7` dialer with incoming/active Dynamic Island call banner (`Answer`, `Decline / End`, `Mute`), PBAP phonebook sync, and a **`Recents`** call-history tab (`Incoming`, `Outgoing`, `Missed`) with 1-click **Message** & **Call**.
- **Instant Messages, Notifications & OTP Extractor:** Read & reply to SMS (`MAP`), view live iOS lockscreen notifications (`ANCS`), and auto-extract `4–8` digit OTP codes into a **10-second** copy toast.
- **Cross-Platform Phone Media:** View and control **Apple Media Service (`AMS` over BLE)** tracks alongside Windows `SMTC` (`Auto | PC | Phone`), or toggle **`Phone Audio`** (`AudioPlaybackConnection`) to stream **Android & iPhone** audio through PC speakers.

### 3. Nearby Drop (Apple AirDrop + Google Quick Share)
- **One Active Radio Mode:** Cleanly toggle between **Apple · AirDrop** and **Android · Quick Share** so wireless radios never conflict.
- **Native Rust Performance:** Powered by compiled Rust binaries (`airoshareplay-airdrop.exe` and `airoshareplay-quickshare.exe`) with fast offline sweep, drag-and-drop sending, inline **Accept / Decline** offers, **Auto-Accept**, and **Keep original HEIC / ProRes** option.
- **Built-in Hardware Check:** Automatically inspects PCIe Wi-Fi hardware on first launch and surfaces clear capability badges so unsupported Wi-Fi cards skip AWDL setup while keeping Quick Share, AirPlay, Chromecast, Bluetooth, and Clipboard ready.

### 4. Screen Mirroring (AirPlay + Chromecast)
- **AirPlay Receiver:** Isolated `WebView2` viewer with `VideoDecoder` + zero-copy `WebGL2` GPU rendering, automatic aspect-ratio sizing, `F11` / double-click fullscreen, and `AAC-ELD` / `ALAC` audio.
- **Chromecast Receiver:** CastV2 protocol receiver (`port 8009`) for Android casting, mutually exclusive with AirPlay/AirDrop with automatic safety switching.

### 5. Built-In Wi-Fi Manager & Plugin Host
- Scan nearby networks, view RSSI signal bars and security modes, connect with saved DPAPI-encrypted credentials, forget networks, auto-repair connectivity across Wi-Fi ↔ Ethernet route switches, and extend device protocols via the **Plugins & Protocols** manager in Settings.

### 6. PIN-Protected PWA Clipboard & iOS Shortcuts
- **iOS-Dock Mobile Web App:** Responsive dark/light PWA with floating bottom dock (`Sync`, `Recent`, `Setup`), upload progress bar, last-5 history filter, and `.local` mDNS pairing.
- **1-Time PIN Security:** Enable **Clipboard Server PIN Lock** in Settings to protect `/`, `/clip`, `/api/state`, `/api/item/*`, and `/shortcuts/*`. Unauthenticated callers see a clean PIN pad (`4–16` chars, 5-attempt `429` IP lockout, `HttpOnly` session cookies, instant **Lock All** revocation).
- **QR Code & Shortcut Ready:** Pairing QR codes and the copied iOS endpoint automatically embed `?pin=` when PIN Lock is enabled; includes Apple-signed `Send to PC.shortcut` and `Copy from PC.shortcut` ([Shortcuts Guide](docs/SHORTCUTS_GUIDE.md)).

---

## Requirements & Wi-Fi Support

- **OS:** Windows 10 (19041+) or Windows 11 (`x64`)
- **Runtimes:** `.NET 8 Desktop Runtime` (bundled in self-contained builds) &amp; `Microsoft Edge WebView2`
- **Quick Share / AirPlay / Chromecast / Clipboard:** Any PC on Wi-Fi or Ethernet on the same LAN as your phone
- **Apple AirDrop (`AWDL`):** Supports **33 active PCIe Wi-Fi card profiles**:
  - **Concurrent Mode *(Wi-Fi + AirDrop together)*:** Intel AX200 / AX201 / AX210 / AX211 / AX411 / Killer AX1650i–AX1690 / AX203 / 9560 (`Qu`/`QuZ`) / BE201 *(experimental)*, MediaTek MT7902 / MT7922 *(5 GHz)* / MT7925 *(5 GHz)*
  - **On-Demand Mode *(switches Wi-Fi during AirDrop)*:** Realtek RTL8852CE / RTL8852BE *(experimental)* / RTL8922AE *(experimental)*, Intel BE200 *(experimental)*, MediaTek MT7921 / MT7927 *(experimental)*

---

## Build & Test from Source

```powershell
# Run full C#, Rust, Service, Loopback & UI test suite
.\scripts\test.ps1

# Build & package portable EXE, Setup installer, and ZIP
.\scripts\package.ps1
```

---

## Author & License

Built by **[Asep Sayyad](https://asepsayyad007.in/)** · Licensed under **[GPL-3.0](LICENSE)**.
