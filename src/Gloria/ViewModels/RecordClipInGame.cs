using System.Diagnostics;
using System.Windows.Input;
using Gloria.Services;

namespace Gloria.ViewModels;

/// <summary>
/// The "Record clip" button beside <see cref="WatchInGame"/> on the Encounter page and the Match page's replay: renders
/// the moment from the demo in CS2 to an MP4 in <c>Videos\Gloria</c>, with the look chosen in the clip options
/// (<see cref="ClipOptionsDialog"/>), then offers to show it.
/// </summary>
public sealed class RecordClipInGame : ObservableObject
{
	private readonly Cs2Launcher _launcher;
	private readonly ClipOptionsDialog _options;
	private readonly Func<ClipRequest?> _request;
	private string? _demoFile;
	private string? _clip;
	private string _status = "";
	private bool _isBusy;

	/// <param name="request">The clip to record now, or null when there's nothing to record.</param>
	public RecordClipInGame(Cs2Launcher launcher, ClipOptionsDialog options, Func<ClipRequest?> request)
	{
		_launcher = launcher;
		_options = options;
		_request = request;
		RecordCommand = new Command(async () => await RecordAsync());
		ShowClipCommand = new Command(ShowClip);
	}

	public ICommand RecordCommand { get; }

	public ICommand ShowClipCommand { get; }

	public bool CanRecord => _launcher.IsInstalled && _demoFile is not null;

	/// <summary>Why the button is off, or what it does.</summary>
	public string Hint => !_launcher.IsInstalled ? "CS2 isn't installed in a Steam library."
		: _demoFile is null ? "The demo file is no longer where it was imported from."
		: "Records this moment from the demo in CS2 to a video in Videos\\Gloria, first person on the player. You choose what is on screen first. "
		  + "CS2 runs through HLAE in insecure mode (no VAC) for it, so a running CS2 is restarted.";

	public string ButtonText => _isBusy ? "Recording…" : "Record clip";

	public string Status { get => _status; private set { if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); } }

	public bool HasStatus => Status.Length > 0;

	/// <summary>Whether the last recording saved a clip that is still there.</summary>
	public bool HasClip => _clip is not null && File.Exists(_clip);

	/// <summary>Called when a demo loads: the file to record from, or null when it is gone.</summary>
	public void Reset(string? demoFile)
	{
		_demoFile = demoFile;
		Status = "";
		SetClip(null);
		OnPropertyChanged(nameof(CanRecord));
		OnPropertyChanged(nameof(Hint));
	}

	private async Task RecordAsync()
	{
		if (!CanRecord || _isBusy || _request() is not { } request)
			return;

		// What is on screen in the clip is chosen first; cancelling there records nothing.
		if (await _options.AskAsync() is not { } look)
			return;

		request = request with { Look = look };
		SetBusy(true);
		SetClip(null);
		try
		{
			var progress = new Progress<string>(s => Status = s);
			var result = await _launcher.RecordClipAsync(request, progress, ConfirmAsync);
			if (result.Status.Length > 0)
				Status = result.Status;
			SetClip(result.File);
		}
		finally
		{
			SetBusy(false);
		}
	}

	private void ShowClip()
	{
		if (HasClip)
			Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_clip}\"") { UseShellExecute = true });
	}

	private void SetClip(string? file)
	{
		_clip = file;
		OnPropertyChanged(nameof(HasClip));
	}

	private void SetBusy(bool busy)
	{
		_isBusy = busy;
		OnPropertyChanged(nameof(ButtonText));
	}

	private static async Task<bool> ConfirmAsync(string title, string message, string accept) =>
		Shell.Current?.CurrentPage is { } page && await page.DisplayAlertAsync(title, message, accept, "Cancel");
}
