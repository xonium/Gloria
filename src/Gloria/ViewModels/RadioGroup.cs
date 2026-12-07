using System.Windows.Input;

namespace Gloria.ViewModels;

/// <summary>One option of a <see cref="RadioGroup{T}"/>, shown as a radio card with a title and a description.</summary>
public class RadioOption : ObservableObject
{
	private static readonly Color SelectedStroke = Color.FromArgb("#3987e5");

	private readonly Action<RadioOption> _selected;
	private bool _isSelected;

	protected RadioOption(string title, string description, Action<RadioOption> selected)
	{
		Title = title;
		Description = description;
		_selected = selected;
		SelectCommand = new Command(() => IsSelected = true);
	}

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

public sealed class RadioOption<T>(T value, string title, string description, Action<RadioOption> selected)
	: RadioOption(title, description, selected)
{
	public T Value { get; } = value;
}

/// <summary>A set of radio options of which one is chosen, starting on <c>current</c> (or the first).</summary>
public sealed class RadioGroup<T> : ObservableObject
{
	public RadioGroup(IEnumerable<(T Value, string Title, string Description)> choices, T current)
	{
		Options = choices.Select(c => new RadioOption<T>(c.Value, c.Title, c.Description, Select)).ToList();
		(Options.FirstOrDefault(o => EqualityComparer<T>.Default.Equals(o.Value, current)) ?? Options[0]).IsSelected = true;
	}

	public IReadOnlyList<RadioOption<T>> Options { get; }

	public T Selected { get; private set; } = default!;

	private void Select(RadioOption option)
	{
		var chosen = (RadioOption<T>)option;
		foreach (var other in Options.Where(o => o != chosen))
			other.IsSelected = false;
		Selected = chosen.Value;
		OnPropertyChanged(nameof(Selected));
	}
}
