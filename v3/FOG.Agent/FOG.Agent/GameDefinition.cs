using System.Collections.Generic;

namespace FOG.Agent;

internal sealed record GameDefinition(string Id, string Name, IReadOnlyList<string> Domains);
