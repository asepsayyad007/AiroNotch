<p align="center">
  <img src="src/AiroSharePlay.App/Assets/aironotch.svg" width="96" height="96" alt="AiroNotch Logo">
</p>

<h1 align="center">AiroNotch</h1>

<p align="center">
  <strong>Dynamic Notch Hub for Windows 10 &amp; 11</strong><br>
  Apple AirDrop (AWDL) &bull; Google Quick Share &bull; Bluetooth Phone Hub &bull; AirPlay &bull; Chromecast &bull; Wi-Fi Manager &bull; PWA Clipboard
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
    <img src="https://img.shields.io/badge/Download%20Setup%20(.exe)-Recommended-0072FF?style=for-the-badge&logo=windows" alt="Download Latest Setup">
  </a>
  <a href="https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Portable-win-x64.exe">
    <img src="https://img.shields.io/badge/Download%20Portable%20(.exe)-Zero%20Install-111827?style=for-the-badge&logo=windows" alt="Download Latest Portable">
  </a>
  <a href="https://github.com/asepsayyad007/AiroNotch/releases/latest">
    <img src="https://img.shields.io/badge/Release%20Notes-Changelog-22C55E?style=for-the-badge&logo=github" alt="Release Notes">
  </a>
</p>

---

**AiroNotch** brings a spring-animated Dynamic Notch to the top-center of Windows (`Hidden`, `Relaxed`, and `Expanded` states). Everything runs locally over your LAN and Bluetooth radios with zero cloud relays.

| Module | What It Does | Core Engine / Protocol |
| :--- | :--- | :--- |
| **Nearby Drop** | Drag-and-drop &amp; receive files/links with iPhone, iPad, Mac &amp; Android | Native Rust AirDrop (`AWDL`) + Google Quick Share |
| **Bluetooth Phone Hub** | App-approved pairing, HFP calls, `Recents`, `Contacts`, `Messages` (`MAP`), Notifications (`ANCS`), OTP popup &amp; verified battery | WinRT `GATT`/`ANCS`/`AMS` + `HFP 1.7` + `PBAP`/`MAP` + `cfgmgr32` |
| **Wireless Display** | Low-latency GPU screen mirroring &amp; audio casting from iOS/macOS or Android | AirPlay (`WebGL2` / `WebCodecs` + `AAC-ELD`/`ALAC`) &amp; CastV2 |
| **Media &amp; Phone Audio** | Unified playback deck (`Auto \| PC \| Phone`) + Bluetooth speaker sink | Windows `SMTC` + Apple `AMS` + `AudioPlaybackConnection` |
| **Wi-Fi Manager** | Scan, connect, forget &amp; auto-repair Wi-Fi ↔ Ethernet route changes | DPAPI Credential Vault + Windows/Service Coordinator |
| **PWA Clipboard** | Sync text, links, photos &amp; files over `.local` mDNS or Apple Shortcuts | Local HTTP + `mDNS (.local)` + 1-Time PIN Lock (`HttpOnly`) |

---

## Visual Feature Walkthrough

### 1. Nearby Drop — Native AirDrop &amp; Google Quick Share
Switch cleanly between **Apple · AirDrop** and **Android · Quick Share** with drag-and-drop sending, inline **Accept / Decline** offers, **Auto-Accept**, **Keep original HEIC/ProRes**, and built-in PCIe Wi-Fi hardware compatibility checks.

<p align="center">
  <img src="docs/media/airdrop-feature.gif" width="760" alt="AiroNotch Nearby Drop (AirDrop & Quick Share) Demo">
</p>

---

### 2. Bluetooth Phone Hub — Live Calls, Messages, Recents &amp; Notifications
- **App-Only Device Profile:** Approve only your trusted phone inside AiroNotch with per-device toggles (`Calls`, `Messages &amp; Contacts`, `Notifications`, `Media &amp; Battery`) while blocking unrelated Windows-connected headphones or peripherals.
- **Calling &amp; Smart Ringtone:** Answer/decline incoming calls right from a Hidden or Relaxed notch, view synced `Recents` &amp; `Contacts`, and sync phone Silent mode automatically (plus a 1-click `Ring` / `Silent` toggle).
- **Contact-Resolved Messages &amp; Instant OTP:** Reads SMS (`MAP`) and live notifications (`ANCS`) resolved against synced contacts, and auto-extracts `4–8` digit OTP codes into a 10-second copy popup.
- **Verified Live Battery:** Holds stale Windows cache and shows a smooth loading bar until the exact over-the-air battery level arrives (`Normal → Connected → Battery`).

<p align="center">
  <img src="docs/media/bluetooth-calls-messages-notifications.gif" width="760" alt="AiroNotch Bluetooth Calls, Messages & Notifications Demo">
</p>

---

### 3. Wireless Screen Mirroring — Apple AirPlay &amp; Android Chromecast
Mirror your iPhone, iPad, Mac, or Android screen in a clean borderless `WebView2` receiver (`VideoDecoder` + zero-copy `WebGL2` rendering, auto aspect ratio, `F11` / double-click fullscreen, and low-latency audio).

<p align="center">
  <img src="docs/media/airplay-mirroring.gif" width="760" alt="AiroNotch Wireless Screen Mirroring Demo">
</p>

---

### 4. Unified Media Deck, Phone Audio &amp; Island Themes
Control PC (`SMTC`) and iPhone (`AMS` over BLE) playback together (`Auto | PC | Phone`), route phone audio (`AudioPlaybackConnection`) through PC speakers, switch live across **6 curated themes** (`Obsidian`, `Midnight`, `Aurora`, `Ocean`, `Sunset`, `FrostLight`), monitor independent Internet status (`Green` / `Red`), and pull mobile clipboard history via the PIN-protected iOS-style PWA ([Shortcuts Guide](docs/SHORTCUTS_GUIDE.md)).

<p align="center">
  <img src="docs/media/music-controls.gif" width="760" alt="AiroNotch Unified Music Controls & Notch Themes Demo">
</p>

---

## Download &amp; Installation

> [!TIP]
> **1-Click Latest Release:** Download [`AiroNotch-Setup-win-x64.exe`](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Setup-win-x64.exe) for the full guided installer, or browse notes &amp; assets on the **[Releases Page](https://github.com/asepsayyad007/AiroNotch/releases/latest)**.

| Package | 1-Click Link | Best For | What's Included |
| :--- | :--- | :--- | :--- |
| **Setup Installer (`.exe`)** *(Recommended)* | [**Download Installer**](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Setup-win-x64.exe) | Everyday desktop use | Full installer with guided setup, background radio service, signed Wi-Fi proxy &amp; TAP bridge drivers, firewall rules, `shortcuts\`, `docs\`, and Start at Sign-In support. |
| **Portable Single EXE (`.exe`)** | [**Download Portable**](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-Portable-win-x64.exe) | Zero-install runs | Self-contained executable for Quick Share, Bluetooth Hub, AirPlay, Chromecast &amp; PWA Clipboard (prompts once with UAC when enabling AirDrop `AWDL`). |
| **Standalone Archive (`.zip`)** | [**Download ZIP**](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/AiroNotch-win-x64.zip) | Manual deployment | Full standalone directory alongside `shortcuts\`, `docs\`, `README.md`, and [`SHA256SUMS.txt`](https://github.com/asepsayyad007/AiroNotch/releases/latest/download/SHA256SUMS.txt). |

<details>
<summary>Verify Checksum (PowerShell)</summary>

```powershell
Get-FileHash .\AiroNotch-Setup-win-x64.exe -Algorithm SHA256
# Compare against SHA256SUMS.txt on the GitHub Release page
```

</details>

---

## Requirements &amp; Hardware Support

- **OS:** Windows 10 (build `19041+`) or Windows 11 (`x64`)
- **Runtimes:** `.NET 8 Desktop Runtime` *(bundled in self-contained installers)* &amp; `Microsoft Edge WebView2`
- **Quick Share / AirPlay / Chromecast / Bluetooth / Clipboard:** Any Windows 10/11 PC on the same LAN / Bluetooth radio
- **Apple AirDrop (`AWDL`):** Supports **33 active PCIe Wi-Fi adapter profiles**:
  - **Concurrent Mode *(Wi-Fi + AirDrop together)*:** Intel AX200 / AX201 / AX210 / AX211 / AX411 / Killer AX1650i–AX1690 / AX203 / 9560 (`Qu`/`QuZ`) / BE201 *(experimental)*, MediaTek MT7902 / MT7922 *(5 GHz)* / MT7925 *(5 GHz)*
  - **On-Demand Mode *(switches Wi-Fi during AirDrop)*:** Realtek RTL8852CE / RTL8852BE *(experimental)* / RTL8922AE *(experimental)*, Intel BE200 *(experimental)*, MediaTek MT7921 / MT7927 *(experimental)*

---

## Build &amp; Test from Source

```powershell
# Run full C#, Rust, Service, Loopback & UI test suite
.\scripts\test.ps1

# Package Portable EXE, Setup Installer, and ZIP bundle
.\scripts\package.ps1
```

---

## Author &amp; License

Built by **[Asep Sayyad](https://asepsayyad007.in/)** &bull; Licensed under **[GPL-3.0](LICENSE)**.
