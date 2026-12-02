using System.Collections.ObjectModel;
using System.Windows.Input;
using Gloria.Core.Classification;
using Gloria.Data;
using Gloria.Data.Import;
using Gloria.Data.Queries;
using Gloria.Graphics;
using Gloria.Services;

namespace Gloria.ViewModels;

/// <param name="Column">Position in the row of tiles.</param>
public sealed record TileItem(string Label, string Value, string Delta, Color DeltaColor, SparklineDrawable Spark, string Foot, int Column);

/// <param name="Bar">Proportional bounds of this period's bar.</param>
/// <param name="Previous">Proportional x of the previous period's marker.</param>
public sealed record HabitItem(string Name, string Description, string Percent, Rect Bar, Rect Previous, bool HasPrevious);

public sealed class OverviewViewModel : ObservableObject
{
	private const string PeriodKey = "overview-period";
	private const int DefaultPeriod = 10;

	private readonly GloriaReadModel _readModel;
	private readonly ProfileState _profiles;
	private readonly ImportQueue _queue;
	private readonly DemoImporter _importer;
	private readonly AppSettings _settings;
	private int? _period;
	private int _refresh;
	private string _previousLabel = "";
	private string _subtitle = "";
	private string _olderText = "";
	private bool _hasData;
	private bool _isEmpty;

	public OverviewViewModel(GloriaReadModel readModel, ProfileState profiles, ImportQueue queue, DemoImporter importer, AppSettings settings)
	{
		_readModel = readModel;
		_profiles = profiles;
		_queue = queue;
		_importer = importer;
		_settings = settings;
		_period = ChoiceOption.LoadPeriod(settings, PeriodKey, DefaultPeriod);
		Periods = ChoiceOption.Periods([10, 20, 50, null], _period, SelectPeriod);
		ReanalyzeCommand = new Command(async () => await ReanalyzeAsync());
		_queue.DemoImported += (_, _) => Page.Request();
		_profiles.CurrentChanged += (_, _) => Page.Request();
	}

	public IReadOnlyList<ChoiceOption> Periods { get; }

	public ObservableCollection<TileItem> Tiles { get; } = [];

	public ObservableCollection<HabitItem> Habits { get; } = [];

	public ObservableCollection<EncounterItem> Review { get; } = [];

	public ObservableCollection<MatchRow> Matches { get; } = [];

	public ICommand ReanalyzeCommand { get; }

	public ICommand AllMatchesCommand { get; } = new Command(async () => await Shell.Current.GoToAsync("//matches"));

	public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

	/// <summary>Legend of the habit bars' markers, e.g. "previous 10 demos"; empty when there is nothing to compare with.</summary>
	public string PreviousLabel
	{
		get => _previousLabel;
		private set
		{
			if (Set(ref _previousLabel, value))
				OnPropertyChanged(nameof(HasPrevious));
		}
	}

	public bool HasPrevious => PreviousLabel.Length > 0;

	public string OlderText { get => _olderText; private set => Set(ref _olderText, value); }

	public bool HasOlder => OlderText.Length > 0;

	public bool HasData { get => _hasData; private set => Set(ref _hasData, value); }

	public bool IsEmpty { get => _isEmpty; private set => Set(ref _isEmpty, value); }

	public string EmptyText => $"No encounters for {_profiles.Current?.Name ?? "this player"} yet. They appear as demos with this player are imported.";

	/// <summary>Refreshes on imports and profile changes only while the page shows; it refreshes when it appears anyway.</summary>
	public VisibleRefresh Page => field ??= new(RefreshAsync);

	public async Task RefreshAsync()
	{
		if (_profiles.Current is not { } profile)
			return;

		// A newer refresh (another period, another profile) wins over one still loading.
		var refresh = ++_refresh;
		var data = await _readModel.OverviewAsync(profile.SteamId, _period ?? int.MaxValue);
		if (refresh != _refresh)
			return;

		var encounters = data.Recent.Sum(d => d.Encounters);
		Subtitle = _period is null || data.Recent.Count < _period
			? $"{profile.Name} · all {data.Recent.Count} demos · {encounters} encounters"
			: $"{profile.Name} · last {data.Recent.Count} of {data.DemoCount} demos · {encounters} encounters";
		PreviousLabel = data.Previous.Count == 0 ? "" : $"previous {data.Previous.Count} demos";
		OlderText = data.OlderVersionDemos == 0
			? ""
			: $"{data.OlderVersionDemos} demos were analyzed by an older version. Their numbers are left out until they are re-analyzed.";
		OnPropertyChanged(nameof(HasOlder));
		HasData = encounters > 0;
		IsEmpty = !HasData;
		OnPropertyChanged(nameof(EmptyText));

		Tiles.Clear();
		foreach (var tile in BuildTiles(data))
			Tiles.Add(tile);

		Habits.Clear();
		var recentTotal = Math.Max(1, encounters);
		var previousTotal = Math.Max(1, data.Previous.Sum(d => d.Encounters));
		foreach (var c in Enum.GetValues<AimCategory>())
		{
			var share = data.Recent.Sum(d => d.HabitCounts[(int)c]) / (double)recentTotal;
			var previous = data.Previous.Count == 0 ? -1 : data.Previous.Sum(d => d.HabitCounts[(int)c]) / (double)previousTotal;
			Habits.Add(new HabitItem(
				Display.Habit(c),
				Display.HabitDescription(c),
				$"{share:P0}",
				new Rect(0, 0, Math.Clamp(share, 0, 1), 1),
				new Rect(Math.Clamp(Math.Max(previous, 0), 0, 1), 0, 2, 1),
				previous >= 0));
		}

		Review.Clear();
		foreach (var e in data.WorthALook)
			Review.Add(EncounterItem.From(e));

		Matches.Clear();
		foreach (var m in data.RecentMatches)
			Matches.Add(MatchRow.From(m));
	}

	private static IEnumerable<TileItem> BuildTiles(OverviewData data)
	{
		static double Ratio(int a, int b) => b == 0 ? double.NaN : (double)a / b;

		var metrics = new (string Label, string Foot, bool HigherIsBetter, Func<DemoStats, double> PerDemo, Func<IReadOnlyList<DemoStats>, double> Total, Func<double, string> Format)[]
		{
			("Duels won", "Kills ÷ (kills + deaths)", true,
				d => Ratio(d.Kills, d.Kills + d.Deaths),
				s => Ratio(s.Sum(d => d.Kills), s.Sum(d => d.Kills + d.Deaths)),
				v => $"{v:P0}"),
			("First-shot hit", "First bullet of the encounter hit", true,
				d => Ratio(d.FirstShotHits, d.FirstShotKnown),
				s => Ratio(s.Sum(d => d.FirstShotHits), s.Sum(d => d.FirstShotKnown)),
				v => $"{v:P0}"),
			("Median time to first shot", "From first sighting · ±0.5 s", false,
				d => d.MedianTimeToFirstShot ?? double.NaN,
				s => Median(s.Select(d => d.MedianTimeToFirstShot ?? double.NaN)),
				v => $"{v:0.00} s"),
			("Median time to kill", "First shot to kill · full-HP opponents", false,
				d => d.MedianTimeToKill ?? double.NaN,
				s => Median(s.Select(d => d.MedianTimeToKill ?? double.NaN)),
				v => $"{v:0.00} s"),
			("Moving first shots", "Above the weapon's accurate speed", false,
				d => Ratio(d.MovingFirstShots, d.Encounters),
				s => Ratio(s.Sum(d => d.MovingFirstShots), s.Sum(d => d.Encounters)),
				v => $"{v:P0}"),
			("Pre-aimed", "Within 5° of the body before the flick", true,
				d => Ratio(d.PreAimed, d.Encounters),
				s => Ratio(s.Sum(d => d.PreAimed), s.Sum(d => d.Encounters)),
				v => $"{v:P0}"),
		};

		foreach (var (m, column) in metrics.Select((m, i) => (m, i)))
		{
			var now = m.Total(data.Recent);
			var before = data.Previous.Count == 0 ? double.NaN : m.Total(data.Previous);
			var delta = now - before;
			var better = delta > 0 == m.HigherIsBetter;
			var deltaText = double.IsNaN(delta)
				? "No earlier demos to compare"
				: Math.Abs(delta) < 1e-9 ? "Same as the previous demos"
				: $"{(delta > 0 ? "+" : "−")}{m.Format(Math.Abs(delta)).Replace("%", " pts")}, {(better ? "better" : "worse")}";
			yield return new TileItem(
				m.Label,
				double.IsNaN(now) ? "—" : m.Format(now),
				deltaText,
				double.IsNaN(delta) || Math.Abs(delta) < 1e-9 ? Display.Muted : better ? Display.Good : Color.FromArgb("#ec835a"),
				new SparklineDrawable { Values = data.Recent.Select(m.PerDemo).ToList() },
				m.Foot,
				column);
		}
	}

	private static double Median(IEnumerable<double> values)
	{
		var sorted = values.Where(v => !double.IsNaN(v)).Order().ToList();
		return sorted.Count == 0 ? double.NaN : sorted[sorted.Count / 2];
	}

	private async void SelectPeriod(ChoiceOption option)
	{
		foreach (var p in Periods)
			p.IsSelected = p == option;
		_period = option.Value;
		ChoiceOption.SavePeriod(_settings, PeriodKey, option.Value);
		await RefreshAsync();
	}

	private async Task ReanalyzeAsync()
	{
		// Each demo keeps its older results until its new analysis is stored.
		await _queue.EnqueueAsync(await _importer.OutdatedPathsAsync(), again: true);
	}
}
