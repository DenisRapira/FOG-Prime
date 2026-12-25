using System.Collections.Generic;

namespace FOG.Protocol;

public sealed record RecoveryReport(string Status, string Evidence, bool Applied, bool Committed, int? EnginePid, IReadOnlyList<RecoverySample> Before, IReadOnlyList<RecoverySample> After, RecoveryMetrics BeforeGateway, RecoveryMetrics AfterGateway);
