using System;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal interface IRecoveryLease : IAsyncDisposable
{
	Task<bool> CommitAsync(RecoveryContext expected, CancellationToken cancellationToken);

	Task RollbackAsync(CancellationToken cancellationToken);
}
