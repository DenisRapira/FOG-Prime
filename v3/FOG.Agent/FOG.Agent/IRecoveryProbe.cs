using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;

namespace FOG.Agent;

internal interface IRecoveryProbe
{
	Task<IReadOnlyList<RecoverySample>> MeasureAsync(CancellationToken cancellationToken);
}
