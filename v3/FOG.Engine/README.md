# Native Engine | targeted.28

This is the Windows x64 C target used by FOG Prime 3.0.0. Its runtime manifest identifier is independent of the application version.

The baseline is the nfq source tree at FOG revision `1c4544b66b466444a1a9412d81f5655fd9f048cd`. The targeted additions were recovered from prior project patches and source snapshots. The end of the TLS classifier was reconstructed from its tests. The resulting x64 executable matches the reference exactly, including its Windows resource and import tables.

- `upstream/nfq/`: engine, packet path, connection tracking, TLS classification, private control channel and driver-free fixtures.
- `targeted-recovery/`: bounded policy, original-stream evidence and offline tests. Selection is limited to eligible new flows. A test host is not a live capture session.
- `build/windows/release.mk`: GCC and GNU ld use separate SOURCE_DATE_EPOCH values for the recorded compiler wall clock and PE link time. No post-link binary edits. Use the [v3 build script](../README.md) for reproduction.
- The existing Windows resource objects and import libraries are retained from the pinned upstream tree. WinDivert and Cygwin are external dependencies. The release does not build or sign a custom driver.

The older top-level Engine in the repository is not this target. See [upstream details](UPSTREAM.md), the [MIT notice](Engine-MIT-LICENSE.txt) and [third-party notices](THIRD_PARTY_NOTICES.md).
