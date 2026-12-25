using System.Collections.Generic;

namespace FOG.Agent;

public interface ICompatibilitySignalSource
{
	IReadOnlyCollection<string> GetActiveSignals();
}
