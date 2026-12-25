using System;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal sealed class StartupOnlyRecoveryTransport : IRecoveryTransport
{
	public bool SupportsNewFlowRules => false;

	public Task<IRecoveryLease> BeginAsync(RecoveryContext expected, CancellationToken cancellationToken)
	{
		throw new NotSupportedException("The current Engine has no authenticated live rule transaction channel.");
	}
}
