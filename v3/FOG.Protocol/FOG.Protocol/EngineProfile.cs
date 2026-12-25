using System.Collections.Generic;

namespace FOG.Protocol;

public sealed record EngineProfile(string Id, int Priority, string Executable, IReadOnlyList<string> Arguments);
