using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Gloria.Core.Game;

namespace Gloria.ViewModels;

/// <summary>
/// The scenario options shown before Replay scenario sets up the moment: what the opponents do
/// (<see cref="BotBehavior"/>) and, when they fight back, how well they aim (<see cref="BotDifficulty"/>).
/// </summary>
public sealed class ScenarioOptionsViewModel : ObservableObject
{
	private readonly TaskCompletionSource<ScenarioBots?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public ScenarioOptionsViewModel(ScenarioBots current)
	{
		Behaviors = new RadioGroup<BotBehavior>(
		[
			(BotBehavior.StandStill, "Stand still",
				"The opponents stand where they stood, facing as they did, and never shoot. For practising the peek and the first shot."),
			(BotBehavior.HoldAndShoot, "Hold and shoot",
				"The opponents stay on their spots, turn to you and shoot back when they see you."),
			(BotBehavior.PlayFreely, "Play freely",
				"CS2's own bots: they fight back from where they stood, then move around the map as bots do."),
		], current.Behavior);
		Difficulties = new RadioGroup<BotDifficulty>(Enum.GetValues<BotDifficulty>().Select(d => (d, d.ToString(), "")), current.Difficulty);
		Behaviors.PropertyChanged += OnChoiceChanged;
		Difficulties.PropertyChanged += OnChoiceChanged;
		AcceptCommand = new Command(() => _result.TrySetResult(new ScenarioBots(Behaviors.Selected, Difficulties.Selected)));
		CancelCommand = new Command(Cancel);
	}

	public RadioGroup<BotBehavior> Behaviors { get; }

	public RadioGroup<BotDifficulty> Difficulties { get; }

	/// <summary>Whether the difficulty matters: only bots that shoot have one.</summary>
	public bool FightBack => Behaviors.Selected != BotBehavior.StandStill;

	/// <summary>
	/// What the difficulty means for the chosen behavior. Only Gloria's own bots (Hold and shoot) have a known reaction
	/// time; Play freely uses CS2's levels. Either way the first shot comes late (see <c>docs/scenario-bots.md</c>).
	/// </summary>
	public string DifficultyNote => (Behaviors.Selected == BotBehavior.HoldAndShoot
			? $"Once it is fighting, a bot reacts in {Seconds(BotBehaviorFiles.ReactionTime(Difficulties.Selected))}. "
			: $"CS2's own {Difficulties.Selected.ToString().ToLowerInvariant()} bots. ")
		+ "Whatever the difficulty, a bot takes about 1.5 s to fire its first shot after the scenario starts. Opponents you kill stay dead.";

	public ICommand AcceptCommand { get; }

	public ICommand CancelCommand { get; }

	/// <summary>The chosen options once Accept is pressed, or null when the options were cancelled.</summary>
	public Task<ScenarioBots?> Result => _result.Task;

	public void Cancel() => _result.TrySetResult(null);

	private void OnChoiceChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName != nameof(RadioGroup<BotBehavior>.Selected))
			return;

		OnPropertyChanged(nameof(FightBack));
		OnPropertyChanged(nameof(DifficultyNote));
	}

	private static string Seconds(double seconds) => $"{seconds.ToString("0.##", CultureInfo.InvariantCulture)} s";
}
