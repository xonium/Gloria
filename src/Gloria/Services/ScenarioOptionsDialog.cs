using Gloria.Core.Game;
using Gloria.Data;
using Gloria.Pages;
using Gloria.ViewModels;

namespace Gloria.Services;

/// <summary>
/// Shows the scenario options before Replay scenario and remembers the last choice (settings <c>scenario-bots</c> and
/// <c>scenario-difficulty</c>), so the next scenario starts on it.
/// </summary>
public sealed class ScenarioOptionsDialog(AppSettings settings)
{
	private const string BehaviorKey = "scenario-bots";
	private const string DifficultyKey = "scenario-difficulty";

	/// <summary>The bot options to set up with, or null when the user cancelled.</summary>
	public async Task<ScenarioBots?> AskAsync()
	{
		if (Shell.Current?.Navigation is not { } navigation)
			return null;

		var current = new ScenarioBots(
			Enum.TryParse<BotBehavior>(settings.Get(BehaviorKey), out var behavior) ? behavior : ScenarioBots.Default.Behavior,
			Enum.TryParse<BotDifficulty>(settings.Get(DifficultyKey), out var difficulty) ? difficulty : ScenarioBots.Default.Difficulty);
		var viewModel = new ScenarioOptionsViewModel(current);
		await navigation.PushModalAsync(new ScenarioOptionsPage(viewModel), animated: false);
		var bots = await viewModel.Result;
		if (navigation.ModalStack.Count > 0)
			await navigation.PopModalAsync(animated: false);

		if (bots is not null)
		{
			settings.Set(BehaviorKey, bots.Behavior.ToString());
			settings.Set(DifficultyKey, bots.Difficulty.ToString());
		}

		return bots;
	}
}
