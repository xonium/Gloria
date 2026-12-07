using System.Windows.Input;
using Gloria.Core.Game;
using Gloria.Services;

namespace Gloria.ViewModels;

/// <summary>
/// The "Replay scenario" button, beside <see cref="WatchInGame"/> on the Encounter page and the Match page's replay:
/// puts the moment on a practice server in CS2, with bots where the opponents stood, doing what was chosen in the
/// scenario options (<see cref="ScenarioOptionsDialog"/>). Its status goes to the same line.
/// </summary>
public sealed class ScenarioInGame : ObservableObject
{
	private readonly Cs2Launcher _launcher;
	private readonly ScenarioOptionsDialog _options;
	private readonly Func<Task<Scenario?>> _scenario;
	private bool _available;
	private string _status = "";
	private bool _isBusy;

	/// <param name="scenario">The moment to set up now, or null when the player isn't alive in it.</param>
	public ScenarioInGame(Cs2Launcher launcher, ScenarioOptionsDialog options, Func<Task<Scenario?>> scenario)
	{
		_launcher = launcher;
		_options = options;
		_scenario = scenario;
		PlayCommand = new Command(async () => await PlayAsync());
	}

	public ICommand PlayCommand { get; }

	public bool CanPlay => _launcher.IsInstalled && _available;

	/// <summary>Why the button is off, or what it does.</summary>
	public string Hint => !_launcher.IsInstalled ? "CS2 isn't installed in a Steam library."
		: !_available ? "This demo was imported before round replays. Re-analyze it to get its scenarios."
		: "Starts a practice round in CS2 on this map, with you and the opponents where you stood at this moment, facing as they did, and the smokes that were up. You choose first whether the opponents stand still or fight back.";

	public string ButtonText => _isBusy ? "Setting up in CS2…" : "Replay scenario";

	public string Status { get => _status; private set { if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus)); } }

	public bool HasStatus => Status.Length > 0;

	/// <summary>Called when a round or an encounter loads: whether its round has a replay to take the positions from.</summary>
	public void Reset(bool available)
	{
		_available = available;
		Status = "";
		OnPropertyChanged(nameof(CanPlay));
		OnPropertyChanged(nameof(Hint));
	}

	private async Task PlayAsync()
	{
		if (!CanPlay || _isBusy)
			return;

		SetBusy(true);
		try
		{
			if (await _scenario() is not { } scenario)
			{
				// A request that found no replay turns the button off; its hint says why.
				Status = CanPlay ? "The player isn't alive at this moment, so there is nothing to set up." : Hint;
				return;
			}

			// What the opponents do is chosen first; cancelling there sets up nothing.
			if (await _options.AskAsync() is not { } bots)
				return;

			var progress = new Progress<string>(s => Status = s);
			var result = await _launcher.PlayScenarioAsync(scenario, bots, progress, ConfirmLeaveGameAsync);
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
		&& await page.DisplayAlertAsync("CS2 is in a game", "Setting up the scenario leaves the game you're in. Leave it?", "Leave and set up", "Cancel");
}
