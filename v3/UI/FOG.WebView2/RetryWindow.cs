namespace FOG.WebView2;

internal sealed class RetryWindow
{
	private int _attempts;
	private long _next;
	public void Reset() { _attempts = 0; _next = 0; }
	public bool TrySchedule(long now)
	{
		if (_attempts >= 3 || now < _next) return false;
		_next = now + (5000L << _attempts++);
		return true;
	}
}
