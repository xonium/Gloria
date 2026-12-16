using System.Diagnostics;
using System.Windows.Input;
using Gloria.ViewModels;

namespace Gloria.Services;

/// <summary>
/// Records the Highlights page's queue into one movie (<see cref="Cs2Launcher.RecordReelAsync"/>) in the background,
/// so it goes on while the user looks at other pages. The page and the sidebar's card both show its progress.
/// </summary>
public sealed class HighlightReel(Cs2Launcher launcher) : ObservableObject
{
	// How long the sidebar card stays after a reel ends.
	private static readonly TimeSpan CardLinger = TimeSpan.FromSeconds(20);

	private CancellationTokenSource? _cancel;
	private bool _isRecording;
	private double _fraction;
	private string _status = "";
	private int _done;
	private int _total;
	private string? _file;
	private IReadOnlyList<string> _skipped = [];
	private bool _showCard;

	public bool IsInstalled => launcher.IsInstalled;

	public bool IsRecording { get => _isRecording; private set { if (Set(ref _isRecording, value)) OnPropertyChanged(nameof(CanCancel)); } }

	public bool CanCancel => IsRecording && _cancel is { IsCancellationRequested: false };

	/// <summary>0 to 1 of the whole reel; it doesn't go back while recording.</summary>
	public double Fraction { get => _fraction; private set => Set(ref _fraction, value); }

	public string Status { get => _status; private set { if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); } }

	public bool HasStatus => Status.Length > 0;

	/// <summary>"Highlight 3 of 7", while recording.</summary>
	public string Counter => _total == 0 ? "" : _done >= _total ? $"{_total} of {_total}" : $"Highlight {_done + 1} of {_total}";

	/// <summary>The sidebar's line: what is being recorded and how far it is.</summary>
	public string CardTitle => IsRecording ? $"Recording highlights {Math.Min(_done + 1, Math.Max(_total, 1))}/{_total}" : HasFile ? "Highlights saved" : "Highlights";

	/// <summary>Shown while recording and for a little while after.</summary>
	public bool ShowCard { get => _showCard; private set => Set(ref _showCard, value); }

	/// <summary>Highlights the last reel left out, and why.</summary>
	public IReadOnlyList<string> Skipped { get => _skipped; private set { if (Set(ref _skipped, value)) OnPropertyChanged(nameof(HasSkipped)); } }

	public bool HasSkipped => Skipped.Count > 0;

	/// <summary>Whether the last reel saved a movie that is still there.</summary>
	public bool HasFile => _file is not null && File.Exists(_file);

	public ICommand CancelCommand => field ??= new Command(Cancel);

	public ICommand ShowFileCommand => field ??= new Command(ShowFile);

	/// <summary>Records the takes in order into <c>Videos\Gloria\&lt;fileName&gt;.mp4</c>.</summary>
	/// <param name="names">What each take is, for the list of the ones left out.</param>
	public async Task StartAsync(IReadOnlyList<ClipRequest> takes, IReadOnlyList<string> names, string fileName)
	{
		if (IsRecording || takes.Count == 0)
			return;

		_cancel = new CancellationTokenSource();
		_file = null;
		_total = takes.Count;
		_done = 0;
		Fraction = 0;
		Skipped = [];
		Status = "Getting ready…";
		IsRecording = true;
		ShowCard = true;
		Changed();
		try
		{
			var progress = new Progress<ReelProgress>(p =>
			{
				if (!IsRecording)
					return;
				if (p.Status.Length > 0)
					Status = p.Status;
				Fraction = Math.Max(Fraction, p.Fraction);
				_done = p.Done;
				Changed();
			});
			var result = await launcher.RecordReelAsync(takes, fileName, progress, ConfirmAsync, _cancel.Token);
			_file = result.File;
			Status = result.Status.Length > 0 ? result.Status : "Stopped: another CS2 action took over.";
			Skipped = result.Skipped
				.OrderBy(s => s.Index)
				.Select(s => $"{(s.Index < names.Count ? names[s.Index] : $"#{s.Index + 1}")}: {s.Reason}")
				.ToList();
			if (result.File is not null)
				Fraction = 1;
		}
		finally
		{
			IsRecording = false;
			_cancel.Dispose();
			_cancel = null;
			Changed();
			_ = HideCardLaterAsync();
		}
	}

	public void Cancel()
	{
		if (_cancel is { IsCancellationRequested: false } cancel)
		{
			cancel.Cancel();
			Status = "Cancelling…";
			OnPropertyChanged(nameof(CanCancel));
		}
	}

	private void ShowFile()
	{
		if (HasFile)
			Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_file}\"") { UseShellExecute = true });
	}

	private async Task HideCardLaterAsync()
	{
		await Task.Delay(CardLinger);
		if (!IsRecording)
			ShowCard = false;
	}

	private void Changed()
	{
		OnPropertyChanged(nameof(Counter));
		OnPropertyChanged(nameof(CardTitle));
		OnPropertyChanged(nameof(HasFile));
	}

	private static async Task<bool> ConfirmAsync(string title, string message, string accept) =>
		Shell.Current?.CurrentPage is { } page && await page.DisplayAlertAsync(title, message, accept, "Cancel");
}
