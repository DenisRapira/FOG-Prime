# FOG Prime 3.0.0 | Reproducible Windows x64 build

The managed UI, Agent, shared protocol and native C Engine in this directory reproduce the corrected Windows release. This is a reconstruction, not an assertion that the historical source text or development history is identical. The acceptance criterion is a byte-for-byte match of all 34 distributed files, including all three executables.

## Prerequisites

- Windows x64, PowerShell 7.4+, .NET SDK 10.0.404, NuGet access or a populated package cache. WebView2 Runtime is needed for the app and UI tests.
- A separate [Cygwin x64](https://cygwin.com/install.html) toolchain. The verified build used GCC 14.4.0-1, binutils 2.47-1, Cygwin and cygwin-devel 3.6.12-1, make 4.4.1-2, zlib-devel 1.4-1, libiconv-devel 1.19-2 and libintl-devel 0.22.5-1. The bundled runtime DLL is a separate dependency, not the compiler's DLL.
- Build as a normal user in a fresh directory. Do not run downloaded build scripts elevated.

## Build and test

Extract the named **FOG-Prime-v3.0.0-source.zip** and open PowerShell in its `v3` directory. Substitute the actual Cygwin directory:

```powershell
./Build.ps1 -CygwinRoot C:/cygwin64
./Test.ps1
```

A Git checkout omits the `inputs/` directory. For that layout use the [original Windows ZIP](https://github.com/DenisRapira/FOG-Prime/releases/download/v3.0.0/FOG-Prime-v3.0.0-win-x64.zip) as a source of **non-EXE** dependencies and notices only:

```powershell
./Build.ps1 -CygwinRoot C:/cygwin64 -RuntimeArchive 'D:/Downloads/FOG-Prime-v3.0.0-win-x64.zip'
```

The two commands above are alternative builds. Existing output directories are never overwritten. The default destination is `artifacts/FOG-Prime-3.0.0`. Use a new `-OutputDirectory` for repeated builds. A mismatched compiler, altered asset or incorrect Agent binding will fail the release check. The original `app/build-info.json` is preserved as release metadata; it describes the original local build, not a later Git commit.

| Executable | SHA-256 |
| --- | --- |
| FOG Prime.exe | `575CEF680C9AB8DC82947A642491BABD2DB7B361DCF28AE481CA0412F6305B47` |
| FOG.Agent.exe | `2E191E4F081D226001757B7ECD4E13265CC5DD5161ADE609060970CE5BADCD54` |
| FOG.Engine.exe | `847E31F89AD13CE8BBE959A562BEB531EAFEA4A03DF61B8BDA9DC49B3784251A` |

## Verification boundaries

1. The build compiles the Engine and runs isolated C checks. Managed tests run local fixtures and private desktops, not a normal FOG instance.
2. On a trusted, isolated Windows test PC, inspect the source and build outputs first. Then run **only** `./Test.ps1 -Native` in elevated PowerShell. Use `-PackageDirectory` for a non-default build. This runs the dry-run profile matrix, a private test host, in-memory TCP selection/replay and packaged Agent control checks. It does not activate the driver or change network settings. A skip is not a pass.
3. For live acceptance, use a separate Windows PC without VPN or an existing FOG session. Record driver state. Start FOG, verify Engine PID, exercise Discord messages and bidirectional voice while playing YouTube for at least 15 minutes. Check for stalls, reconnects and PID changes during a new Gateway connection. Verify cleanup on exit. Repeat during a real partial outage before claiming recovery. Check game filtering separately with a supported game. Service probes are not proof of working media.

[Engine provenance](FOG.Engine/README.md) | [License](LICENSE) | [Third-party notices](THIRD_PARTY_NOTICES.md)
