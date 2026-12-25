<div align="center">

# FOG Prime

**Discord and YouTube connectivity for Windows**

[![Download Windows x64](https://img.shields.io/badge/Download_Windows_x64-v3.0.0-a4f32d?style=for-the-badge&labelColor=152329)](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/FOG-Prime-v3.0.0-win-x64.zip)
[![Release notes](https://img.shields.io/badge/Release_notes-Modern_Glass-bde7df?style=for-the-badge&labelColor=152329)](https://github.com/DenisRapira/FOG-Prime/releases/tag/v3.0.0)

[Quick start](#quick-start) · [Features](#features) · [Verify download](#verify-download) · [Source and licenses](#source-and-licenses)

<img src="docs/assets/modern-glass-v3.png" width="370" alt="FOG Prime 3.0.0 in the Ready state, showing the color server illustration, game booster, Pulse and Network Settings" />

<sub>Actual Windows interface with simulated connection data. The app currently uses Russian labels.</sub>

</div>

## Quick start

FOG Prime checks Discord and YouTube separately, selects a bundled network profile and remembers what worked on your network. It runs locally without a FOG account or a hosted FOG relay.

1. Download **[FOG-Prime-v3.0.0-win-x64.zip](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/FOG-Prime-v3.0.0-win-x64.zip)** from [GitHub Releases](https://github.com/DenisRapira/FOG-Prime/releases/tag/v3.0.0).
2. Extract the **whole folder** to a new location. Close any older instance before starting the new one.
3. Run **`FOG Prime.exe`** and review the Windows elevation prompt. Keep `app/` and `notices/` next to the launcher.

Windows x64 and Microsoft Edge WebView2 Runtime are required. The .NET runtime is included. Minimize to keep FOG running, or close the main window to stop its processes. To roll back, close v3.0.0 and reopen the previous folder.

> [!IMPORTANT]
> The application executables are unsigned. The driver's signature does not sign the app. Download only from the official release and verify the checksum before running it.

## Features

| Control | What it does |
| :--- | :--- |
| **Network mode** | Shows startup, verification and readiness. Partial access and a detected VPN have separate states. |
| **Game booster** | Manually toggles additional destination-based rules. These can affect other apps using the same networks. |
| **Pulse** | Graphs download and upload over 60 seconds or five minutes. Shows Discord Gateway latency and a separate YouTube check. |
| **Network Settings** | Shows adapter details and full copyable addresses. Checks DNS on request. Clearing the Windows DNS cache requires confirmation and affects all applications. |
| **My Addresses** | Manages custom domains locally, without another overlapping window. |
| **Updates** | Opens the official release page when a newer build is available. Updates are not silently installed. |

The **Modern Glass** release adds keyboard and pointer feedback, reduced-motion support and a full-color server animation in the Ready state. [Read the release notes](docs/RELEASE-3.0.0.md).

### What the checks mean

- **Discord:** Gateway ping measures a heartbeat round trip, not voice chat latency. A positive result does not confirm two-way audio.
- **YouTube:** An endpoint response does not guarantee uninterrupted video playback.
- **VPN:** A successful check through a VPN is not evidence that the FOG Engine restored access.
- **Games:** FOG cannot repair a stalled server or guarantee compatibility with every game or anti-cheat.

Connectivity checks contact the services being tested. Update checks contact GitHub. Do not post unredacted logs, tokens or personal paths in issues. See [Security](SECURITY.md) for private reporting.

## Verify download

Compare the result with [SHA256SUMS.txt](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/SHA256SUMS.txt) or the SHA-256 below for the **94,665,192-byte** Windows ZIP:

```powershell
Get-FileHash .\FOG-Prime-v3.0.0-win-x64.zip -Algorithm SHA256
```

```text
ec428863ae3ec2a110baaee8166a3c53596e5b3f3757f4aba855fda4ce962428
```

## Source and licenses

**[v3 build instructions](v3/README.md)** | [UI](v3/UI) | [Agent](v3/FOG.Agent) | [Native Engine](v3/FOG.Engine) | [Protocol](v3/FOG.Protocol) | [Tests](v3/Tests)

All three FOG executables can be rebuilt from source. Download [FOG-Prime-v3.0.0-source.zip](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/FOG-Prime-v3.0.0-source.zip) for the recovered C and .NET projects, build inputs, tests and dependency sources. The original `v3.0.0` Git tag and root 2.x projects predate the recovered source. Use [v3/](v3/) for current builds.

Original FOG Prime code is available under the [MIT License](LICENSE). Third-party software retains its own terms. See [Third-party notices](THIRD_PARTY_NOTICES.md) and the bundled `notices/` directory. Cygwin and WinDivert remain separate dependencies.

[Release history](https://github.com/DenisRapira/FOG-Prime/releases) · [Support](SUPPORT.md) · [Security policy](SECURITY.md)
