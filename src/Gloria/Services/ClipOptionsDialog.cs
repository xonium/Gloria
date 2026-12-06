using Gloria.Core.Game;
using Gloria.Data;
using Gloria.Pages;
using Gloria.ViewModels;

namespace Gloria.Services;

/// <summary>
/// Shows the clip options before a recording and remembers the look chosen last (setting <c>clip-look</c>), so the
/// next clip starts on it.
/// </summary>
public sealed class ClipOptionsDialog(AppSettings settings)
{
	private const string LookKey = "clip-look";

	/// <summary>The look to record with, or null when the user cancelled.</summary>
	public async Task<ClipLook?> AskAsync()
	{
		if (Shell.Current?.Navigation is not { } navigation)
			return null;

		var current = Enum.TryParse<ClipLook>(settings.Get(LookKey), out var saved) ? saved : ClipLook.Minimal;
		var viewModel = new ClipOptionsViewModel(current);
		await navigation.PushModalAsync(new ClipOptionsPage(viewModel), animated: false);
		var look = await viewModel.Result;
		if (navigation.ModalStack.Count > 0)
			await navigation.PopModalAsync(animated: false);

		if (look is { } chosen)
			settings.Set(LookKey, chosen.ToString());
		return look;
	}
}
