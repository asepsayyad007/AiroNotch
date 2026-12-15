# Third-Party Notices

AiroSharePlay incorporates or interoperates with the following open-source projects:

- **TwinDesk** (`https://github.com/InukaAsith/TwinDesk`) — Licensed under GNU General Public License v3.0 (GPL-3.0).  
  The AirPlay Screen Mirroring & Audio receiver, PlayFair session handling, mDNS advertisement, ALAC decoder, and WebCodecs viewer in `src/engines/airplay/` are adapted from TwinDesk's AirPlay implementation (which itself adapts **UxPlay**, GPL-3.0).

- **NekoDrop** (`https://github.com/zheznanohana/nekodrop`) — Licensed under GNU General Public License v2.0-only / v3.0.  
  Native Rust AirDrop, Google Quick Share & transfer crates (`nekodrop-airdrop`, `nekodrop-quickshare`, `nekodrop-plugin-sdk`, `nekodrop-transfer`, GPL-2.0-only) compiled into `airoshareplay-airdrop.exe` and `airoshareplay-quickshare.exe` in `src/engines/rust/`, plus AWDL/Wi-Fi supervisor logic incorporated in `src/AiroSharePlay.Service/`.

- **TAP-Windows NDIS6 (`tap0901` / `tapinstall.exe`)** (`https://github.com/OpenVPN/tap-windows6`) — Licensed under GNU General Public License v2.0 (GPL-2.0) and Microsoft WHCP signed.  
  Bundled in `runtime/tap/` so AiroSharePlay can provision its dedicated Concurrent Wi-Fi bridge adapter out of the box.

- **Atoll (`dynamic-island-windows`)** (`https://github.com/Fuwni/dynamic-island-windows`) — Licensed under MIT License (Copyright (c) 2026 mykolaichechelnytskyi).  
  Spring physics (`Spring`, `SpringEase`), top-notch docked geometry (`DockedGeometry`), cursor-yield pass-by handling (`CursorYield`), and native non-activating topmost overlay helpers in `src/AiroSharePlay.DynamicIsland/` are adapted cleanly under MIT.
