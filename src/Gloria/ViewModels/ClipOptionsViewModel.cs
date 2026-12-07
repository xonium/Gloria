using System.Windows.Input;
using Gloria.Core.Game;

namespace Gloria.ViewModels;

/// <summary>
/// The clip options shown before recording: what is on screen in the clip, one of <see cref="ClipLook"/>. A demo only
/// has the spectator's HUD, so the looks range from nothing on screen to the full spectator HUD with x-ray.
/// </summary>
public sealed class ClipOptionsViewModel : ObservableObject
{
	private readonly TaskCompletionSource<ClipLook?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public ClipOptionsViewModel(ClipLook current)
	{
		Looks = new RadioGroup<ClipLook>(
		[
			(ClipLook.Minimal, "Minimal",
				"Only the crosshair and the kill feed are shown. Your kills are highlighted in the feed, as in a match."),
			(ClipLook.Clean, "Clean",
				"Nothing but the game and your gun: no crosshair, no kill feed and no HUD."),
			(ClipLook.SpectatorHud, "Spectator HUD",
				"The HUD a demo shows: health, ammo, radar, the round clock, the kill feed, and both teams' money and weapons. No outlines through walls."),
			(ClipLook.SpectatorHudXray, "Spectator HUD with x-ray",
				"The spectator HUD, plus every player's outline and name through walls, as CS2 shows a demo."),
		], current);
		AcceptCommand = new Command(() => _result.TrySetResult(Looks.Selected));
		CancelCommand = new Command(Cancel);
	}

	public RadioGroup<ClipLook> Looks { get; }

	public ICommand AcceptCommand { get; }

	public ICommand CancelCommand { get; }

	/// <summary>The chosen look once Accept is pressed, or null when the options were cancelled.</summary>
	public Task<ClipLook?> Result => _result.Task;

	public void Cancel() => _result.TrySetResult(null);
}
