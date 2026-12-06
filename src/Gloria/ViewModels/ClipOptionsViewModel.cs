using System.Windows.Input;
using Gloria.Core.Game;

namespace Gloria.ViewModels;

/// <summary>One look a clip can have, as a radio option in the clip options.</summary>
public sealed class ClipLookOption : ObservableObject
{
	private static readonly Color SelectedStroke = Color.FromArgb("#3987e5");

	private readonly Action<ClipLookOption> _selected;
	private bool _isSelected;

	public ClipLookOption(ClipLook look, string title, string description, Action<ClipLookOption> selected)
	{
		Look = look;
		Title = title;
		Description = description;
		_selected = selected;
		SelectCommand = new Command(() => IsSelected = true);
	}

	public ClipLook Look { get; }

	public string Title { get; }

	public string Description { get; }

	public ICommand SelectCommand { get; }

	public bool IsSelected
	{
		get => _isSelected;
		set
		{
			if (!Set(ref _isSelected, value))
				return;

			OnPropertyChanged(nameof(Stroke));
			if (value)
				_selected(this);
		}
	}

	/// <summary>The card's outline: the accent on the chosen option.</summary>
	public Color Stroke => IsSelected ? SelectedStroke : Colors.Transparent;
}

/// <summary>
/// The clip options shown before recording: what is on screen in the clip, one of <see cref="ClipLook"/>. A demo only
/// has the spectator's HUD, so the looks range from nothing on screen to the full spectator HUD with x-ray.
/// </summary>
public sealed class ClipOptionsViewModel : ObservableObject
{
	private readonly TaskCompletionSource<ClipLook?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public ClipOptionsViewModel(ClipLook current)
	{
		Options =
		[
			new(ClipLook.Minimal, "Minimal",
				"Only the crosshair and the kill feed are shown. Your kills are highlighted in the feed, as in a match.", Select),
			new(ClipLook.Clean, "Clean",
				"Nothing but the game and your gun: no crosshair, no kill feed and no HUD.", Select),
			new(ClipLook.SpectatorHud, "Spectator HUD",
				"The HUD a demo shows: health, ammo, radar, the round clock, the kill feed, and both teams' money and weapons. No outlines through walls.", Select),
			new(ClipLook.SpectatorHudXray, "Spectator HUD with x-ray",
				"The spectator HUD, plus every player's outline and name through walls, as CS2 shows a demo.", Select),
		];
		(Options.FirstOrDefault(o => o.Look == current) ?? Options[0]).IsSelected = true;
		AcceptCommand = new Command(() => _result.TrySetResult(Selected));
		CancelCommand = new Command(Cancel);
	}

	public IReadOnlyList<ClipLookOption> Options { get; }

	public ClipLook Selected { get; private set; }

	public ICommand AcceptCommand { get; }

	public ICommand CancelCommand { get; }

	/// <summary>The chosen look once Accept is pressed, or null when the options were cancelled.</summary>
	public Task<ClipLook?> Result => _result.Task;

	public void Cancel() => _result.TrySetResult(null);

	private void Select(ClipLookOption option)
	{
		Selected = option.Look;
		foreach (var other in Options.Where(o => o != option))
			other.IsSelected = false;
	}
}
