using System.Diagnostics;

namespace Gloria.ViewModels;

/// <summary>
/// Drives a replay at about 60 frames a second: each frame it passes the real seconds since the last one to
/// <c>advance</c>, which moves the replay on and returns false once it reached the end.
/// </summary>
public sealed class PlaybackClock(Func<double, bool> advance)
{
	private readonly Stopwatch _clock = new();
	private IDispatcherTimer? _timer;

	public bool IsRunning { get; private set; }

	/// <summary>Raised when the clock starts or stops, including when <c>advance</c> stops it.</summary>
	public event Action<bool>? RunningChanged;

	public void Start()
	{
		if (IsRunning)
			return;

		_timer ??= CreateTimer();
		_clock.Restart();
		IsRunning = true;
		_timer.Start();
		RunningChanged?.Invoke(true);
	}

	public void Stop()
	{
		_timer?.Stop();
		if (!IsRunning)
			return;

		IsRunning = false;
		RunningChanged?.Invoke(false);
	}

	private IDispatcherTimer CreateTimer()
	{
		var timer = Application.Current!.Dispatcher.CreateTimer();
		timer.Interval = TimeSpan.FromMilliseconds(16);
		timer.Tick += (_, _) =>
		{
			var elapsed = _clock.Elapsed.TotalSeconds;
			_clock.Restart();
			if (!advance(elapsed))
				Stop();
		};
		return timer;
	}
}
