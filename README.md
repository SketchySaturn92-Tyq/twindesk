<div align="center">

# TwinDesk (邻屏)

**Share one keyboard and mouse across two Windows PCs over LAN, and pull any guest app or desktop onto your host screen on demand.**

**English** | [简体中文](README.zh-CN.md)

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D6?logo=windows)](#build-from-source)
[![Language](https://img.shields.io/badge/C%23-.NET%20Framework%204-512BD4)](#project-structure)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

<img src="assets/panel-en.png" alt="TwinDesk Control Panel (English)" width="760" />

</div>

## Features

- **Zero External Dependencies, Single-File Build**: Pure C# (.NET Framework 4 / WinForms) compiled directly into a single portable executable using Windows' built-in `csc.exe`—no third-party runtimes or installers required.
- **Seamless Edge Crossing**: Move your mouse past the configured host screen edge (Left / Right / Top / Bottom) to smoothly take control of the guest PC. Subtle edge glow indicates active remote control; move back across the edge or press `F12` to return to the host.
- **On-Demand App & Desktop Pull**:
  - While controlling the guest, drag any app's title bar toward the host edge—or press `F10`—to pull that app into an interactive viewer window on the host.
  - Press `Shift + F10` or click **View Desktop** to view and control the entire guest desktop.
  - Drag the viewer title bar toward the guest edge (until *"Release to return"* appears) or press `F12` to send it back; the app keeps running on the guest.
- **Native Pixel Clarity & Low-Power Pacing**:
  - Ordinary edge crossing forwards input events only (zero video capture overhead).
  - Viewer windows preserve native pixels up to `3840 × 2160` (`1:1` and `Fit` modes with pan), using incremental dirty-region encoding scheduled up to `144 Hz` and automatically idling when static.
- **Mutual TLS & One-Click LAN Guest Handoff**:
  - First-time pairing verifies device names and a 3-group pairing code on both PCs; all traffic uses mutually authenticated TLS 1.2 with DPAPI-protected per-user credentials.
  - Built-in temporary LAN download page lets you deploy or update the guest PC with optional persistent screen-access permissions.
- **Bilingual UI (English / 简体中文)**:
  - Switch between English and Simplified Chinese anytime from the panel header (`EN` / `中文`) or the system tray menu—persisted automatically without restarting.

## Project Structure

```text
.
├── keyboard/            # Core app (LAN discovery, mutual TLS, KVM input, edge crossing, capture/viewer, tray & panel UI, Lang.cs)
├── src/                 # Shared screen-edge geometry & Windows app.manifest
├── tests/               # Unit & integration tests (protocol, flow control, reconnect, UI layout, capture, etc.)
├── assets/              # Control panel screenshots (English & Chinese)
├── build.ps1            # Build entry point
└── build-keyboard.ps1   # Procedural icon generator, test runner, and csc.exe build script
```

## Build from Source

### Requirements

- Windows 10 / 11 (with built-in .NET Framework 4.x `csc.exe` and PowerShell)
- Active private IPv4 LAN connection

### Build Commands

Open PowerShell in the repository root:

```powershell
# Compile executable (default output: 邻屏.exe)
.\build.ps1

# Compile with a custom filename
.\build.ps1 -Output "TwinDesk.exe"

# Run test suite before compiling
.\build.ps1 -Test
```

> **Note**: During compilation, `tests/Personalize.cs` embeds the builder's host certificate fingerprint, machine name, and LAN IP as the `TwinDesk.Anchor` manifest resource so the guest PC can identify its host during first pairing. Do not redistribute your locally compiled `.exe` to untrusted parties.

## Quick Start

1. **Pair Devices**: Run the compiled executable on the host PC, then open the LAN download URL shown in the host panel on your guest PC. Verify the 3-group pairing code on both computers.
2. **Everyday Edge Crossing**:
   - Push the mouse past your configured host edge to enter the guest; move back or press `F12` to return to the host.
   - `Ctrl + Alt + F12` pauses/resumes the connection.
   - Left-click the tray icon to open the panel; right-click for quick actions, language switching, pause, or exit.
3. **Pull & Return Windows**:
   - On the guest, drag an app title bar toward the host edge or press `F10` (`Shift + F10` for full desktop).
   - Switch between **Fit**, **1:1**, and **Pan** in the viewer toolbar.
   - Drag the viewer toward the guest edge or press `F12` to return the window.

## Network Ports

| Port | Protocol | Purpose |
| --- | --- | --- |
| `45838` | TCP | Mutually authenticated TLS 1.2 session (KVM & viewer frames) |
| `45838` | UDP | Local LAN host discovery |
| `8787` | TCP | Temporary LAN guest download/update page (auto-closes within 30 min) |

## Security & Privacy

- Device certificates, pairing trust, and screen-access grants are stored under `%LOCALAPPDATA%\TwinDesk\Keyboard` and encrypted with Windows DPAPI for the current user. Never share this folder.
- Designed for trusted local area networks only. Do not expose to the public internet or use it to bypass Windows lock screens.

## License

[MIT](LICENSE)
