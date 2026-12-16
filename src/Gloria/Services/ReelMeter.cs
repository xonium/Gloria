namespace Gloria.Services;

/// <summary>
/// Turns the steps of recording a reel into one fraction for a progress bar. Each step is weighed in seconds of
/// expected work: starting CS2, loading each demo, and for each take the jump plus its length plus saving it, then
/// joining the parts. While a take records, the bar moves on by the time passed, against its length times how much
/// slower than real time the previous take recorded, and stops just short of the take's end until it is done.
/// </summary>
internal sealed class ReelMeter : IProgress<string>, IDisposable
{
	private const double PrepareWeight = 10;
	private const double LoadWeight = 20;
	private const double SeekWeight = 3;
	private const double PartWeight = 1;

	// The share of a take the bar may reach before CS2 says it is done.
	private const double RecordingCap = 0.95;

	private readonly IProgress<ReelProgress> _progress;
	private readonly int _count;
	private readonly double _total;
	private readonly double _stitchWeight;
	private readonly object _gate = new();
	private double _done;
	private int _doneTakes;
	private string _status = "";

	// Wall-clock seconds per second of demo, measured on the last take; HLAE renders every frame, so it can be slower.
	private double _speed = 1.5;
	private DateTime? _recordingSince;
	private double _recordingSeconds;
	private CancellationTokenSource? _ticker;

	public ReelMeter(IReadOnlyList<ClipRequest> takes, IProgress<ReelProgress> progress)
	{
		_progress = progress;
		_count = takes.Count;
		var seconds = takes.Sum(t => t.Seconds);
		_stitchWeight = 2 + 0.02 * seconds;
		_total = PrepareWeight
			+ LoadWeight * takes.Select(t => t.DemoFile).Distinct(StringComparer.OrdinalIgnoreCase).Count()
			+ takes.Sum(TakeWeight)
			+ _stitchWeight;
	}

	/// <summary>The launcher's status lines, which keep the bar where it is.</summary>
	public IProgress<string> Text => this;

	public void Report(string value)
	{
		lock (_gate)
			_status = value;
		Send(null);
	}

	public void Prepared() => Add(PrepareWeight);

	public void Loaded() => Add(LoadWeight);

	/// <summary>A take starts: the jump to it.</summary>
	public void Taking(int index) => Send(null);

	/// <summary>The demo resumed and the take's frames are coming.</summary>
	public void Recording(double seconds)
	{
		lock (_gate)
		{
			_recordingSince = DateTime.UtcNow;
			_recordingSeconds = seconds;
		}

		StopTicker();
		var ticker = _ticker = new CancellationTokenSource();
		_ = TickAsync(ticker.Token);
	}

	/// <summary>A take is over, recorded or not.</summary>
	public void Recorded(ClipRequest take)
	{
		StopTicker();
		lock (_gate)
		{
			if (_recordingSince is { } since && _recordingSeconds > 0)
				_speed = Math.Clamp((DateTime.UtcNow - since).TotalSeconds / _recordingSeconds, 0.5, 10);
			_recordingSince = null;
		}

		Finish(take);
	}

	/// <summary>A take that wasn't tried.</summary>
	public void Skipped(ClipRequest take) => Finish(take);

	public void Stitching()
	{
		lock (_gate)
			_status = "Joining the highlights…";
		Send(null);
	}

	/// <summary>How much of the movie is written, 0 to 1.</summary>
	public void Stitched(double share) => Send(_stitchWeight * Math.Clamp(share, 0, 1));

	public void Done()
	{
		lock (_gate)
		{
			_done = _total;
			_status = "Saved.";
		}

		Send(null);
	}

	public void Dispose() => StopTicker();

	private static double TakeWeight(ClipRequest take) => SeekWeight + take.Seconds + PartWeight;

	private void Finish(ClipRequest take)
	{
		lock (_gate)
		{
			_done += TakeWeight(take);
			_doneTakes++;
		}

		Send(null);
	}

	private void Add(double weight)
	{
		lock (_gate)
			_done += weight;
		Send(null);
	}

	private async Task TickAsync(CancellationToken ct)
	{
		try
		{
			while (!ct.IsCancellationRequested)
			{
				double extra;
				lock (_gate)
				{
					if (_recordingSince is not { } since)
						return;
					var expected = Math.Max(_recordingSeconds * _speed, 0.5);
					var share = Math.Min((DateTime.UtcNow - since).TotalSeconds / expected, RecordingCap);
					extra = SeekWeight + share * _recordingSeconds;
				}

				Send(extra);
				await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	private void StopTicker()
	{
		_ticker?.Cancel();
		_ticker?.Dispose();
		_ticker = null;
	}

	private void Send(double? extra)
	{
		ReelProgress report;
		lock (_gate)
		{
			var fraction = Math.Clamp((_done + (extra ?? 0)) / Math.Max(_total, 1), 0, 1);
			report = new ReelProgress(_status, fraction, _doneTakes, _count);
		}

		_progress.Report(report);
	}
}
