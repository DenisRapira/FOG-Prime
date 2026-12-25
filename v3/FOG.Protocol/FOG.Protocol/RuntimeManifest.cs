using System.Collections.Generic;

namespace FOG.Protocol;

public sealed record RuntimeManifest(string Version, string UpstreamCommit, IReadOnlyDictionary<string, string> Sha256);
