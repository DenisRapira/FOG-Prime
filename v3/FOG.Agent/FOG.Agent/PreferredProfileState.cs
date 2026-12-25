using System;

namespace FOG.Agent;

public sealed record PreferredProfileState(int Version, string ProfileId, DateTimeOffset VerifiedAt, string? Context = null);
