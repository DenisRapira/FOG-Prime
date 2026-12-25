# FOG Prime v3.0.0 | Modern Glass

**Windows x64** · [Download the app](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/FOG-Prime-v3.0.0-win-x64.zip) · [Full source](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/FOG-Prime-v3.0.0-source.zip) · [SHA-256 checksums](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/SHA256SUMS.txt)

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

### Source and verification

- **FOG-Prime-v3.0.0-source.zip** includes the UI, Agent, protocol, native Engine C source, build scripts, tests and input files. Cygwin and WinDivert source archives are included under `dependencies/`. No prebuilt FOG executable is used as a build input.
- **SHA256SUMS.txt** covers the Windows and developer ZIP files. GitHub's automatic archives for the original v3.0.0 tag are older; use the named source ZIP.
- All three rebuilt executables match the corrected Windows package byte for byte. The UI, Agent and Engine use the same release hashes. The native runtime retains its historical identifier `2.0.3-targeted.28`.
- Tests cover isolated Windows desktops, TLS parsing, policy transitions, all eight profile/filter combinations and a driver-free control host. These checks do not certify live voice, uninterrupted video playback or game compatibility on every network.

The original Windows ZIP is unchanged. See the [build guide](https://github.com/DenisRapira/FOG-Prime/tree/main/v3) for exact versions and verification steps.
