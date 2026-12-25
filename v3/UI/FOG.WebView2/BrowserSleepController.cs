using System;
using System.Threading.Tasks;

namespace FOG.WebView2;

internal sealed class BrowserSleepController(Func<Task<bool>> suspend, Action resume) : IDisposable
{
	private Task? _transition;

	private long _revision;

	private bool _disposed;

	private bool _restoreFailed;

	internal bool WantsSleep { get; private set; }

	internal Task SetMinimizedAsync(bool minimized)
	{
		if (_disposed)
		{
			return Task.CompletedTask;
		}
		if (_transition != null && WantsSleep == minimized && !_restoreFailed && !_transition.IsFaulted)
		{
			return _transition;
		}
		WantsSleep = minimized;
		_revision++;
		if (!minimized)
		{
			ResumeBrowser();
			if (_transition == null || _transition.IsCompleted)
			{
				_transition = Task.CompletedTask;
			}
			return _transition;
		}
		if (_transition == null || _transition.IsCompleted)
		{
			_transition = ReconcileAsync();
		}
		return _transition;
	}

	private async Task ReconcileAsync()
	{
		while (!_disposed)
		{
			long revision = _revision;
			if (!WantsSleep)
			{
				ResumeBrowser();
				break;
			}
			await suspend();
			if (_disposed || revision == _revision)
			{
				break;
			}
		}
	}

	private void ResumeBrowser()
	{
		try
		{
			resume();
			_restoreFailed = false;
		}
		catch
		{
			_restoreFailed = true;
			throw;
		}
	}

	public void Dispose()
	{
		_disposed = true;
		_revision++;
	}
}
