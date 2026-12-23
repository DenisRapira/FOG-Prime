# FOG Prime v3.0.0 | Modern Glass

**Windows x64** · [Download the app](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/FOG-Prime-v3.0.0-win-x64.zip) · [SHA-256](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/FOG-Prime-v3.0.0-win-x64.zip.sha256)

This is the corrected build. The server illustration now keeps its original colors when the connection reaches **Ready** or **Connected via VPN**.

### What's new since 2.0.3

- **Modern Glass.** Translucent controls, animated switches, keyboard focus feedback and a short confirmation pulse. The animations respect reduced motion.
- **Pulse.** Watch upload and download over 60 seconds or five minutes. Discord and YouTube have separate results. Gateway latency measures a heartbeat round trip, not the time to open a connection or the latency of a voice call.
- **Network Settings.** Inspect adapters, copy complete addresses, check DNS and clear the Windows DNS cache with confirmation. Clearing the cache affects all apps and does not change your DNS servers.
- **My Addresses.** Manage custom domains locally. The editor opens in place of its parent panel.
- **Connection status.** A partial outage is shown separately. FOG distinguishes a detected VPN from an active Engine session and explains when it cannot start.

### Install or update

1. Download **FOG-Prime-v3.0.0-win-x64.zip**. Extract the entire folder to a new location.
2. Close the previous version, then run **FOG Prime.exe**. Keep the adjacent `app` and `notices` folders.
3. Review the Windows administrator prompt. The application executables are unsigned. The .NET runtime is bundled; Microsoft Edge WebView2 Runtime is required.

To roll back, close v3.0.0 and reopen the previous installation. The app interface is in Russian.

### Verify your download

```powershell
Get-FileHash .\FOG-Prime-v3.0.0-win-x64.zip -Algorithm SHA256
```

**ZIP SHA-256** (94,665,192 bytes):

```text
ec428863ae3ec2a110baaee8166a3c53596e5b3f3757f4aba855fda4ce962428
```

The corrected build passed 117 isolated main-window checks, including a rendered-color check. The update did not change the Agent, Engine, driver or profiles from the initial 3.0.0 candidate. Service checks do not certify voice quality, video playback or compatibility on every network.

**Source note:** This is a locally built Windows distribution. GitHub's automatic source archives reflect the public repository, whose application sources are still at 2.0.3. They do not reproduce the 3.0.0 binaries. Dependency sources are separate from the app download.
