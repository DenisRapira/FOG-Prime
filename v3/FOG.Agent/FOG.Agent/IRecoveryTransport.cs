using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal interface IRecoveryTransport
{
	bool SupportsNewFlowRules { get; }

	Task<IRecoveryLease> BeginAsync(RecoveryContext expected, CancellationToken cancellationToken);
}
