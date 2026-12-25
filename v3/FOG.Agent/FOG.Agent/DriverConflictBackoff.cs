using System;
using System.Collections.Generic;

namespace FOG.Agent;

public sealed class DriverConflictBackoff
{
	private readonly object _sync = new object();

	private readonly Queue<DateTimeOffset> _failures = new Queue<DateTimeOffset>();

	private DateTimeOffset? _pauseUntil;

	public DateTimeOffset RecordFailure(DateTimeOffset now)
	{
		lock (_sync)
		{
			DateTimeOffset result;
			while (_failures.TryPeek(out result) && now - result > TimeSpan.FromMinutes(5L))
			{
				_failures.Dequeue();
			}
			_failures.Enqueue(now);
			_pauseUntil = now + _failures.Count switch
			{
				1 => TimeSpan.FromSeconds(2L), 
				2 => TimeSpan.FromSeconds(10L), 
				_ => TimeSpan.FromMinutes(1L), 
			};
			return _pauseUntil.Value;
		}
	}

	public bool TryGetActivePause(DateTimeOffset now, out DateTimeOffset pauseUntil)
	{
		lock (_sync)
		{
			DateTimeOffset? pauseUntil2 = _pauseUntil;
			if (pauseUntil2.HasValue)
			{
				DateTimeOffset valueOrDefault = pauseUntil2.GetValueOrDefault();
				if (valueOrDefault > now)
				{
					pauseUntil = valueOrDefault;
					return true;
				}
			}
			pauseUntil = default;
			return false;
		}
	}

	public void Reset()
	{
		lock (_sync)
		{
			_failures.Clear();
			_pauseUntil = null;
		}
	}
}
