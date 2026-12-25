using System;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal sealed class HealthRefreshSignal
{
	private readonly SemaphoreSlim _signal = new SemaphoreSlim(0, 1);

	public void Request()
	{
		try
		{
			_signal.Release();
		}
		catch (SemaphoreFullException)
		{
		}
	}

	public Task<bool> WaitAsync(TimeSpan interval, CancellationToken cancellationToken)
	{
		return _signal.WaitAsync(interval, cancellationToken);
	}
}
