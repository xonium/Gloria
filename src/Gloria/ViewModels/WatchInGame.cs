using System.Windows.Input;
using Gloria.Services;

namespace Gloria.ViewModels;

/// <summary>The "Watch in CS2" button and its status line, shared by the Encounter page and the Match page's replay.</summary>
public sealed class WatchInGame : ObservableObject
{
	private readonly Cs2Launcher _launcher;
	private readonly Func<DemoWatchRequest?> _request;
	private string? _demoFile;
	private string _status = "";
	private bool _isBusy;

	/// <param name="request">The demo, tick and player to watch now, or null when there's nothing to watch.</param>
	public WatchInGame(Cs2Launcher launcher, Func<DemoWatchRequest?> request)
	{
		_launcher = launcher;
		_request = request;
		WatchCommand = new Command(async () => await WatchAsync());
	}

	public ICommand WatchCommand { get; }

	public bool CanWatch => _launcher.IsInstalled && _demoFile is not null;

	/// <summary>Why the button is off, or what it does.</summary>
	public string Hint => !_launcher.IsInstalled ? "CS2 isn't installed in a Steam library."
		: _demoFile is null ? "The demo file is no longer where it was imported from."
		: "Opens this demo in CS2 two seconds before this moment, paused, following the player.";

	public string ButtonText => _isBusy ? "Opening in CS2…" : "Watch in CS2";

	public string Status { get => _status; private set { if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); } }

	public bool HasStatus => Status.Length > 0;

	/// <summary>Called when a demo loads: the file to play, or null when it is gone.</summary>
	public void Reset(string? demoFile)
	{
		_demoFile = demoFile;
		Status = "";
		OnPropertyChanged(nameof(CanWatch));
		OnPropertyChanged(nameof(Hint));
	}

	private async Task WatchAsync()
	{
		if (!CanWatch || _request() is not { } request)
			return;

		SetBusy(true);
		try
		{
			var progress = new Progress<string>(s => Status = s);
			var result = await _launcher.WatchAsync(request, progress, ConfirmLeaveGameAsync);
			if (result.Length > 0)
				Status = result;
		}
		finally
		{
			SetBusy(false);
		}
	}

	private void SetBusy(bool busy)
	{
		_isBusy = busy;
		OnPropertyChanged(nameof(ButtonText));
	}

	private static async Task<bool> ConfirmLeaveGameAsync() =>
		Shell.Current?.CurrentPage is { } page
		&& await page.DisplayAlertAsync("CS2 is in a game", "Playing the demo leaves the game you're in. Leave it?", "Leave and play", "Cancel");
}
