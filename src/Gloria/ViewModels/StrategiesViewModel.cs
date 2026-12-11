using System.Collections.ObjectModel;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using Gloria.Core.Ingestion;
using Gloria.Core.Maps;
using Gloria.Core.OffAngles;
using Gloria.Core.Replays;
using Gloria.Core.Strategies;
using Gloria.Core.Tactics;
using Gloria.Data;
using Gloria.Data.Queries;
using Gloria.Graphics;
using Gloria.Services;

namespace Gloria.ViewModels;

/// <summary>One strategy in the list: tap to play its plan.</summary>
public sealed class StrategyRow(Strategy strategy, Action<StrategyRow> select) : ObservableObject
{
	private bool _selected;
	private string? _nickname;

	public Strategy Strategy { get; } = strategy;

	/// <summary>The name the user gave it, or null.</summary>
	public string? Nickname
	{
		get => _nickname;
		set
		{
			if (Set(ref _nickname, string.IsNullOrWhiteSpace(value) ? null : value))
			{
				OnPropertyChanged(nameof(Name));
				OnPropertyChanged(nameof(Description));
				OnPropertyChanged(nameof(HasDescription));
			}
		}
	}

	/// <summary>The nickname, or the name made from what the plan does.</summary>
	public string Name => Nickname ?? Strategy.Name;

	/// <summary>Under a nickname, what the plan does.</summary>
	public string Description => Nickname is null ? "" : Strategy.Name;

	public bool HasDescription => Nickname is not null;

	public string Rounds => Strategy.Stats.Rounds.ToString();

	public string WinRate => $"{Strategy.Stats.WinRate * 100:0}%";

	public string Smoothed => $"{Strategy.Stats.SmoothedWinRate * 100:0}%";

	public string Added => Strategy.Stats.WinProbabilityAdded is { } added ? $"{added * 100:+0;−0;0}" : "—";

	public Color AddedColor => Strategy.Stats.WinProbabilityAdded switch
	{
		> 0.03 => Display.GoodText,
		< -0.03 => Display.LossText,
		_ => Display.Text2,
	};

	public bool LowData => Strategy.Stats.LowData;

	public bool IsSelected
	{
		get => _selected;
		set
		{
			if (Set(ref _selected, value))
				OnPropertyChanged(nameof(Background));
		}
	}

	public Color Background => IsSelected ? Display.Panel2 : Colors.Transparent;

	public ICommand Select => field ??= new Command(() => select(this));
}

/// <summary>A round played the strategy's way: opens the Match page's replay of it.</summary>
public sealed class StrategyExampleRow(StrategyRound round, string date) : ObservableObject
{
	public string When { get; } = $"{date} · round {round.Source.Round}";

	public string Result => round.Won ? "Won" : "Lost";

	public Color ResultColor => round.Won ? Display.GoodText : Display.LossText;

	public string Expected => round.ExpectedWin is { } e ? $"{e * 100:0}%" : "—";

	public ICommand Open => field ??= new Command(async () =>
		await Shell.Current.GoToAsync($"match?demo={round.Source.DemoId}&round={round.Source.Round}"));
}

/// <summary>
/// Strategies: the ways each side played a map in every imported demo, grouped by how alike they were, ranked by how
/// much more they won than the buys predicted, and each played back as a plan on the radar (docs/strategies.md).
/// </summary>
public sealed class StrategiesViewModel : ObservableObject
{
	private const string MapKey = "strategies-map";
	private const string SideKey = "strategies-side";
	private const string BuyKey = "strategies-buy";
	private const string HeatKey = "strategies-heat";

	/// <summary>Deaths stay on the map this long, fading.</summary>
	private const float DeathSeconds = 3;

	/// <summary>The heat at a second pools the positions this many seconds either side, so it doesn't flicker.</summary>
	private const float HeatSpread = 1;
	private const float MinViewUnits = 3000;

	private static readonly JsonSerializerOptions PlanJson = new()
	{
		WriteIndented = true,
		IncludeFields = true, // Vector3
		NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, // NaN while dead
		Converters = { new JsonStringEnumConverter() },
	};

	private readonly GloriaReadModel _readModel;
	private readonly AppSettings _settings;
	private readonly GameArt _gameArt;
	private readonly WinModelTraining _winModel;
	private readonly PlaybackClock _playback;
	private readonly StrategyNicknameStore _nicknames;
	private readonly Dictionary<(HeatMode Mode, int Second, bool Lower), HeatGrid> _heat = [];
	private IReadOnlyList<StrategyMap> _maps = [];
	private StrategyResult? _result;
	private Strategy? _strategy;
	private RoundReplay? _plan;
	private MapArt? _art;
	private (float[]? Upper, float[]? Lower) _masks;
	private RectF _view;
	private Team _side;
	private BuyType? _buy;
	private bool _lower;
	private HeatMode _heatMode;
	private bool _showResponse;
	private bool _isEditingName;
	private string _nicknameDraft = "";
	private string _responseTitle = "";
	private string _responseSetup = "";
	private string _responseText = "";
	private string _rotationText = "";
	private StrategyRow? _selectedRow;
	private int _selectedMapIndex = -1;
	private int _refresh;
	private bool _hasData;
	private bool _isLoading;
	private bool _isPlaying;
	private double _position;
	private double _maxPosition = 1;
	private double _speed = 2;
	private string _subtitle = "";
	private string _emptyText = "";
	private string _notes = "";
	private string _planTitle = "";
	private string _planSummary = "";
	private string _exportStatus = "";

	public StrategiesViewModel(GloriaReadModel readModel, AppSettings settings, GameArt gameArt, WinModelTraining winModel, ImportQueue queue)
	{
		_readModel = readModel;
		_settings = settings;
		_gameArt = gameArt;
		_winModel = winModel;
		_nicknames = new StrategyNicknameStore(settings);
		_heatMode = settings.Get(HeatKey) switch
		{
			"off" => HeatMode.Off,
			"ours" => HeatMode.Ours,
			_ => HeatMode.Theirs,
		};
		_side = settings.Get(SideKey) == "ct" ? Team.CounterTerrorist : Team.Terrorist;
		_buy = settings.Get(BuyKey) switch
		{
			"all" => null,
			var saved when Enum.TryParse<BuyType>(saved, out var b) => b,
			_ => BuyType.Full,
		};
		Sides =
		[
			new ChoiceOption("T side", (int)Team.Terrorist, SelectSide) { IsSelected = _side == Team.Terrorist },
			new ChoiceOption("CT side", (int)Team.CounterTerrorist, SelectSide) { IsSelected = _side == Team.CounterTerrorist },
		];
		Buys = new (string Label, BuyType? Buy)[] { ("Full buy", BuyType.Full), ("Force", BuyType.Force), ("Eco", BuyType.Eco), ("Pistol", BuyType.Pistol), ("All", null) }
			.Select(b => new ChoiceOption(b.Label, (int?)b.Buy, SelectBuy) { IsSelected = b.Buy == _buy })
			.ToList();
		Speeds = new[] { 1.0, 2, 4 }.Select(v => new SpeedOption(v, SelectSpeed) { IsSelected = v == _speed }).ToList();
		_playback = new PlaybackClock(Advance);
		_playback.RunningChanged += running => IsPlaying = running;
		PlayCommand = new Command(TogglePlay);
		ToggleLevelCommand = new Command(() =>
		{
			_lower = !_lower;
			OnPropertyChanged(nameof(LevelText));
			UpdateMap();
		});
		HeatModes = HeatOptions();
		ToggleResponseCommand = new Command(() =>
		{
			_showResponse = !_showResponse;
			OnPropertyChanged(nameof(ResponseToggleText));
			ShowPlan();
		});
		RenameCommand = new Command(() =>
		{
			if (_selectedRow is null)
				return;
			NicknameDraft = _selectedRow.Nickname ?? "";
			IsEditingName = true;
		});
		SaveNameCommand = new Command(() => SaveNickname(NicknameDraft));
		ClearNameCommand = new Command(() => SaveNickname(null));
		CancelNameCommand = new Command(() => IsEditingName = false);
		ExportCommand = new Command(async () => await ExportAsync());
		queue.DemoImported += (_, _) => Page.Request();
		_winModel.ModelChanged += (_, _) => Page.Request();
		_winModel.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName == nameof(WinModelTraining.Status))
				OnPropertyChanged(nameof(ModelStatus));
		};
	}

	public IReadOnlyList<ChoiceOption> Sides { get; }

	public IReadOnlyList<ChoiceOption> Buys { get; }

	public IReadOnlyList<SpeedOption> Speeds { get; }

	public ObservableCollection<string> MapNames { get; } = [];

	public int SelectedMapIndex
	{
		get => _selectedMapIndex;
		set
		{
			if (!Set(ref _selectedMapIndex, value) || value < 0 || value >= _maps.Count)
				return;

			_settings.Set(MapKey, _maps[value].Map);
			// Let the Picker's dropdown close before the page rebuilds, as Compare does.
			MainThread.BeginInvokeOnMainThread(async () => await LoadAsync(++_refresh));
		}
	}

	public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

	public string ModelStatus => _winModel.Status;

	/// <summary>Why the numbers may be rough: few rounds, or rounds stored before buys were kept.</summary>
	public string Notes
	{
		get => _notes;
		private set
		{
			if (Set(ref _notes, value))
				OnPropertyChanged(nameof(HasNotes));
		}
	}

	public bool HasNotes => Notes != "";

	public bool HasData
	{
		get => _hasData;
		private set
		{
			if (Set(ref _hasData, value))
				OnPropertyChanged(nameof(IsEmpty));
		}
	}

	public bool IsEmpty => !HasData;

	public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

	public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }

	public ObservableCollection<StrategyRow> Strategies { get; } = [];

	public bool HasNoStrategies => Strategies.Count == 0;

	public ObservableCollection<StrategyExampleRow> Examples { get; } = [];

	public StrategyMapDrawable Map { get; } = new();

	/// <summary>Raised when the map needs drawing again; the page invalidates its GraphicsView.</summary>
	public event EventHandler? Redraw;

	public string PlanTitle { get => _planTitle; private set => Set(ref _planTitle, value); }

	public string PlanSummary { get => _planSummary; private set => Set(ref _planSummary, value); }

	public bool HasPlan => _plan is not null;

	public bool HasLevels => _art?.Lower is not null;

	public string LevelText => _lower ? "Show upper level" : "Show lower level";

	/// <summary>Heat off, where the strategy's side stood in its wins, or where the other side stood in all its rounds.</summary>
	public IReadOnlyList<ChoiceOption> HeatModes { get; private set; }

	public ICommand ToggleLevelCommand { get; }

	public ICommand ToggleResponseCommand { get; }

	public string ResponseToggleText => $"{(_showResponse ? "Hide" : "Show")} typical {SideName(Other(_side))} paths";

	/// <summary>What the heat and the crosses on the map are, at the current second.</summary>
	public string HeatLegend
	{
		get
		{
			if (_strategy is not { } strategy)
				return "";
			var them = Other(_side) == Team.CounterTerrorist ? "CTs" : "Terrorists";
			var heat = _heatMode switch
			{
				HeatMode.Theirs => $"Heat: where the {them} were at {Clock((float)_position)} (± {HeatSpread:0} s) in the strategy's {Count(strategy.Rounds.Count, "round", "rounds")}. ",
				HeatMode.Ours => $"Heat: where the {SideName(_side)} players were at {Clock((float)_position)} in the rounds it won. ",
				_ => "",
			};
			return heat + $"Crosses: deaths in those rounds over the last {DeathSeconds:0} s, orange Terrorists and blue CTs.";
		}
	}

	/// <summary>Whether the strategy's rounds have the other side's paths (all stored rounds do).</summary>
	public bool HasResponse => _strategy?.Response is not null;

	public string ResponseTitle { get => _responseTitle; private set => Set(ref _responseTitle, value); }

	/// <summary>The other side's typical setup against the strategy, named as its own strategies are.</summary>
	public string ResponseSetup { get => _responseSetup; private set => Set(ref _responseSetup, value); }

	/// <summary>Where each of the other side's roles started and who rotated, in the typical response.</summary>
	public string ResponseText { get => _responseText; private set => Set(ref _responseText, value); }

	/// <summary>How often they rotated over all the strategy's rounds, and how it went either way.</summary>
	public string RotationText { get => _rotationText; private set => Set(ref _rotationText, value); }

	public ICommand RenameCommand { get; }

	public ICommand SaveNameCommand { get; }

	public ICommand ClearNameCommand { get; }

	public ICommand CancelNameCommand { get; }

	public bool IsEditingName
	{
		get => _isEditingName;
		private set
		{
			if (Set(ref _isEditingName, value))
				OnPropertyChanged(nameof(IsShowingName));
		}
	}

	public bool IsShowingName => !IsEditingName;

	public string NicknameDraft { get => _nicknameDraft; set => Set(ref _nicknameDraft, value); }

	public string RenameText => _selectedRow?.Nickname is null ? "Nickname" : "Rename";

	public ICommand PlayCommand { get; }

	public ICommand ExportCommand { get; }

	public string ExportStatus
	{
		get => _exportStatus;
		private set
		{
			if (Set(ref _exportStatus, value))
				OnPropertyChanged(nameof(HasExportStatus));
		}
	}

	public bool HasExportStatus => ExportStatus != "";

	public bool IsPlaying
	{
		get => _isPlaying;
		private set
		{
			if (Set(ref _isPlaying, value))
				OnPropertyChanged(nameof(PlayText));
		}
	}

	public string PlayText => IsPlaying ? "Pause" : "Play";

	/// <summary>Seconds since the freeze end.</summary>
	public double Position
	{
		get => _position;
		set
		{
			if (Set(ref _position, Math.Clamp(value, 0, MaxPosition)))
			{
				OnPropertyChanged(nameof(ClockText));
				UpdateMap();
			}
		}
	}

	public double MaxPosition { get => _maxPosition; private set => Set(ref _maxPosition, Math.Max(1, value)); }

	public string ClockText => $"{(int)Position / 60}:{(int)Position % 60:00}";

	public string Explanation =>
		"Every imported round is compared with every other of the same map, side and buy: rounds whose players went the same ways and threw the same grenades to the same spots at the same times form a strategy. "
		+ "Win prob added is how much more often (in percentage points) the strategy won than the win-probability model expected from both teams' buys; win rates are pulled toward the side's usual rate until there are enough rounds. "
		+ "The plan is built from the strategy's winning rounds: each role's most typical path, and the grenades thrown in at least half of them, at their median spot and time, with a dashed line from where they were thrown. "
		+ "The heat shows where the other side really was at each second in all of the strategy's rounds, and the crosses where players died, so you see where they are likely to be and where the fights happen. "
		+ "The other side's typical paths are built the same way as the plan from all of the strategy's rounds, won or lost, but separately from it, so they don't react to the plan: read them for where each player starts and who rotates, not for where they meet. A rotation is a player who stayed at one site (within about 1,100 units of where the bomb is usually planted) and then at the other; against an execute only rotations to its site count. "
		+ "It follows the first minute for the Terrorists and 40 seconds for the CTs. Nicknames stay with the strategy that holds most of the rounds it had when it was named, so they survive new imports. Few rounds make rough numbers: treat a strategy marked Low data as an idea, not a finding.";

	public VisibleRefresh Page => field ??= new(RefreshAsync);

	public void Stop() => _playback.Stop();

	public async Task RefreshAsync()
	{
		var refresh = ++_refresh;
		_ = _winModel.CheckAsync();
		var maps = await _readModel.StrategyMapsAsync();
		if (refresh != _refresh)
			return;

		_maps = maps;
		var current = _selectedMapIndex >= 0 && _selectedMapIndex < MapNames.Count ? MapNames[_selectedMapIndex] : _settings.Get(MapKey);
		var names = maps.Select(m => m.Map).ToList();
		if (!names.SequenceEqual(MapNames))
		{
			MapNames.Clear();
			foreach (var name in names)
				MapNames.Add(name);
		}

		_selectedMapIndex = maps.Count == 0 ? -1 : Math.Max(0, names.IndexOf(current ?? ""));
		OnPropertyChanged(nameof(SelectedMapIndex));
		OnPropertyChanged(nameof(ModelStatus));
		if (maps.Count == 0)
		{
			HasData = false;
			EmptyText = "No round replays yet. Import some demos on the Import page; pro demos help too.";
			Subtitle = "";
			return;
		}

		await LoadAsync(refresh);
	}

	private async Task LoadAsync(int refresh)
	{
		if (_selectedMapIndex < 0 || _selectedMapIndex >= _maps.Count)
			return;

		var map = _maps[_selectedMapIndex];
		IsLoading = true;
		var model = _winModel.Model;
		// Decoding a map's replays and comparing every pair of rounds takes a moment: off the UI thread.
		var result = await Task.Run(() => _readModel.StrategiesAsync(map.Map, _side, _buy, model));
		var art = await _gameArt.MapAsync(map.Map);
		var masks = art is null
			? default
			: (await _gameArt.MaskAsync(art, lower: false), art.Lower is null ? null : await _gameArt.MaskAsync(art, lower: true));
		if (refresh != _refresh)
			return;

		IsLoading = false;
		if (_art?.Projection.Name != art?.Projection.Name)
		{
			_lower = false;
			OnPropertyChanged(nameof(LevelText));
		}

		_result = result;
		_art = art;
		_masks = masks;
		OnPropertyChanged(nameof(HasLevels));

		var book = result.Book;
		HasData = true;
		EmptyText = "";
		Subtitle = $"{map.Map} · {SideName(_side)} · {(_buy is { } b ? BuyTypes.Label(b).ToLowerInvariant() : "every buy")} · "
			+ $"{Count(book.Rounds.Count, "round", "rounds")} from {Count(map.Demos, "demo", "demos")}, {Count(book.Strategies.Count, "strategy", "strategies")}";
		BuildNotes(map);

		var previous = _strategy?.Rounds[0].Source;
		Strategies.Clear();
		var nicknames = StrategyNicknames.Match(
			book.Strategies.Select(s => (IReadOnlyCollection<string>)s.Rounds.Select(r => result.KeyOf(r.Source)).ToList()).ToList(),
			_nicknames.For(book.Map, _side));
		for (var i = 0; i < book.Strategies.Count; i++)
			Strategies.Add(new StrategyRow(book.Strategies[i], SelectStrategy) { Nickname = nicknames[i]?.Name });
		OnPropertyChanged(nameof(HasNoStrategies));

		var pick = Strategies.FirstOrDefault(r => previous is { } p && r.Strategy.Rounds.Any(x => x.Source == p)) ?? Strategies.FirstOrDefault();
		if (pick is null)
			ShowStrategy(null);
		else
			SelectStrategy(pick);
	}

	private void BuildNotes(StrategyMap map)
	{
		if (_result is not { } result)
			return;

		var notes = new List<string>();
		var book = result.Book;
		if (book.Rounds.Count < 2 * Core.Strategies.StrategyClusterer.MinRounds)
			notes.Add($"Only {Count(book.Rounds.Count, "round", "rounds")} of this kind on {map.Map}, too few to group. Import more demos of the map; pro demos add many.");
		else if (book.Unclustered > 0)
			notes.Add($"{Count(book.Unclustered, "round", "rounds")} fit no strategy and are left out.");
		if (_buy is not null && result.RoundsWithoutEconomy > 0)
			notes.Add($"{Count(result.RoundsWithoutEconomy, "round has", "rounds have")} no buy yet (imported before buys were kept), so only \"All\" includes them. Re-analyze on the Overview page.");
		Notes = string.Join(" ", notes);
	}

	private void SelectStrategy(StrategyRow row)
	{
		foreach (var r in Strategies)
			r.IsSelected = r == row;
		_selectedRow = row;
		IsEditingName = false;
		OnPropertyChanged(nameof(RenameText));
		ShowStrategy(row.Strategy);
	}

	private void SaveNickname(string? name)
	{
		IsEditingName = false;
		if (_selectedRow is not { } row || _result is not { } result)
			return;

		name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
		_nicknames.Set(result.Book.Map, _side, row.Nickname, name, row.Strategy.Rounds.Select(r => result.KeyOf(r.Source)));
		// Another strategy holding the same nickname loses it: names are unique per map and side.
		foreach (var other in Strategies.Where(r => r != row && r.Nickname == name && name is not null))
			other.Nickname = null;
		row.Nickname = name;
		PlanTitle = row.Name;
		OnPropertyChanged(nameof(RenameText));
		ShowSummary();
	}

	private void ShowStrategy(Strategy? strategy)
	{
		_playback.Stop();
		_strategy = strategy;
		_heat.Clear();
		ExportStatus = "";
		Examples.Clear();
		OnPropertyChanged(nameof(HasResponse));
		if (strategy is null || _result is not { } result)
		{
			_plan = null;
			_selectedRow = null;
			PlanTitle = "";
			PlanSummary = "";
			ResponseTitle = ResponseSetup = ResponseText = RotationText = "";
			OnPropertyChanged(nameof(HasPlan));
			UpdateMap();
			return;
		}

		MaxPosition = strategy.Plan.Recording.Seconds;
		_position = 0;
		OnPropertyChanged(nameof(Position));
		OnPropertyChanged(nameof(ClockText));
		OnPropertyChanged(nameof(HasPlan));

		PlanTitle = _selectedRow?.Name ?? strategy.Name;
		ShowSummary();
		DescribeResponse(strategy);

		foreach (var r in strategy.Rounds)
			Examples.Add(new StrategyExampleRow(r, Display.ShortDate(result.PlayedAt.GetValueOrDefault(r.Source.DemoId))));
		ShowPlan();
	}

	/// <summary>Builds the replay of the plan, with the other side's response when it shows, and redraws.</summary>
	private void ShowPlan()
	{
		if (_strategy is not { } strategy)
			return;
		var response = _showResponse ? strategy.Response?.Plan.Recording : null;
		_plan = PlanReplay.From(strategy.Plan, response);
		// The other side's area is in view even with its paths hidden: the heat shows it.
		_view = ViewOf(strategy, strategy.Response?.Plan.Recording);
		UpdateMap();
	}

	private void ShowSummary()
	{
		if (_strategy is not { } strategy)
			return;
		var stats = strategy.Stats;
		var summary = $"Won {stats.Wins} of {stats.Rounds} ({stats.WinRate * 100:0}%), {stats.SmoothedWinRate * 100:0}% smoothed against {stats.Baseline * 100:0}% for the side";
		if (stats.Expected is { } expected && stats.WinProbabilityAdded is { } added)
			summary += $"; the buys gave {expected * 100:0}%, so {added * 100:+0;−0;0} points added";
		if (strategy.Plan.PlantSite is { } site && strategy.Plan.PlantSeconds is { } at)
			summary += $". Plants {site} at {Clock(at)}";
		PlanSummary = (_selectedRow?.Nickname is null ? "" : $"{strategy.Name}. ") + summary + ".";
	}

	/// <summary>The other side's typical response in words: who held what, who rotated when, and how often that happened.</summary>
	private void DescribeResponse(Strategy strategy)
	{
		if (strategy.Response is not { } response)
		{
			ResponseTitle = ResponseSetup = ResponseText = RotationText = "";
			return;
		}

		var them = response.Side == Team.CounterTerrorist ? "CTs" : "Terrorists";
		ResponseTitle = $"How the {them} played against it";
		ResponseSetup = $"Most often: {response.Setup}";

		var roles = response.Plan.Recording.Roles;
		var lines = new List<string>();
		for (var i = 0; i < roles.Count; i++)
		{
			var rotations = response.Rotations.Where(r => r.Role == i).ToList();
			// A player who gets to a site only after the setup is going there, not holding it.
			var first = RotationFinder.Visits(roles[i], _result!.Book.Sites).FirstOrDefault();
			var start = response.Starts[i] is not { } site ? "mid or between sites"
				: first.From > StrategyNamer.SetupSeconds ? $"reaches {site} at {Clock(first.From)}"
				: $"at {site}";
			var line = $"{roles[i].Name}: {start}";
			foreach (var r in rotations)
				line += $", leaves {r.From} at {Clock(r.Left)} for {r.To} (there at {Clock(r.Arrived)})";
			if (rotations.Count == 0 && roles[i].LastAlive is { } last && last < response.Plan.Recording.Seconds - 1)
				line += $", dies by {Clock(last)}";
			lines.Add(line);
		}

		ResponseText = string.Join("\n", lines);

		var stats = response.Stats;
		if (stats.Rounds == 0)
		{
			RotationText = "";
			return;
		}

		var toward = stats.Toward is { } t ? $" to {t}" : "";
		var moved = response.Side == Team.CounterTerrorist ? "rotated" : "switched sites";
		var text = $"In {stats.Rotated} of {stats.Rounds} rounds at least one of the {them} {moved}{toward}";
		if (stats.MedianLeft is { } left)
			text += $", the first leaving at {Clock(left)} (median), {stats.MeanRotators:0.#} {(stats.MeanRotators < 1.05 ? "player" : "players")} on average";
		text += ".";
		var notRotated = stats.Rounds - stats.Rotated;
		if (stats.Rotated > 0 && notRotated > 0)
			text += $" {SideName(_side)} won {Percent(stats.WonRotated, stats.Rotated)} when they {(response.Side == Team.CounterTerrorist ? "rotated" : "did")} and {Percent(stats.WonNotRotated, notRotated)} when they didn't.";
		RotationText = text;
	}

	private static string Percent(int part, int whole) => $"{part * 100.0 / whole:0}% ({part}/{whole})";

	private static string Clock(float seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

	private static Team Other(Team side) => side == Team.Terrorist ? Team.CounterTerrorist : Team.Terrorist;

	private IReadOnlyList<ChoiceOption> HeatOptions() =>
		new (string Label, HeatMode Mode)[] { ("No heat", HeatMode.Off), ($"{SideName(_side)} in wins", HeatMode.Ours), ($"Where {SideName(Other(_side))}s are", HeatMode.Theirs) }
			.Select(o => new ChoiceOption(o.Label, (int)o.Mode, SelectHeat) { IsSelected = o.Mode == _heatMode })
			.ToList();

	private void SelectHeat(ChoiceOption option) => SetHeat((HeatMode)option.Value!.Value);

	/// <summary>Picks the heat layer; also used by the dev hooks.</summary>
	public void SetHeat(HeatMode mode)
	{
		_heatMode = mode;
		_settings.Set(HeatKey, mode switch { HeatMode.Off => "off", HeatMode.Ours => "ours", _ => "theirs" });
		foreach (var o in HeatModes)
			o.IsSelected = o.Value == (int)mode;
		UpdateMap();
	}

	private void UpdateMap()
	{
		Map.Art = _art;
		Map.Plan = _plan;
		Map.Names = _strategy is { } s ? PlanReplay.Names(s.Plan, _showResponse ? s.Response?.Plan.Recording : null) : new Dictionary<ulong, string>();
		Map.Tick = _position * PlanReplay.TickRate;
		Map.View = _view;
		Map.Lower = _lower && _art?.Lower is not null;
		Map.Heat = _heatMode == HeatMode.Off ? null : HeatNow();
		Map.Deaths = DeathsNow();
		OnPropertyChanged(nameof(HeatLegend));
		Map.Message = _art is null && _result is not null ? $"No radar for {_result.Book.Map}."
			: _plan is null && _result is not null ? "No strategy to show for this side and buy yet."
			: "";
		Redraw?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>
	/// As heat at this second: where the strategy's winning rounds had the side's players, or where the other side's
	/// players were in all of its rounds.
	/// </summary>
	private HeatGrid? HeatNow()
	{
		if (_strategy is not { } strategy || _art is not { } art)
			return null;

		var second = (int)Math.Round(_position);
		var lower = _lower && art.Lower is not null;
		if (_heat.TryGetValue((_heatMode, second, lower), out var cached))
			return cached;

		var rounds = strategy.Rounds.Where(r => r.Won).ToList();
		if (rounds.Count == 0)
			rounds = strategy.Rounds.ToList();
		var recordings = _heatMode == HeatMode.Theirs
			? strategy.Rounds.Select(r => r.Opponents).OfType<TacticRecording>()
			: rounds.Select(r => r.Recording);
		var times = Enumerable.Range(0, (int)(2 * HeatSpread / TacticRecording.SampleSeconds) + 1)
			.Select(i => second - HeatSpread + i * TacticRecording.SampleSeconds)
			.ToList();
		var points = recordings
			.SelectMany(r => r.Roles.SelectMany(role => times.Select(t => role.At(t))))
			.OfType<Vector3>()
			.Where(p => art.Lower is null || art.Projection.IsLower(p.Z) == lower)
			.Select(p => new Vector2(p.X, p.Y))
			.ToList();
		var heat = points.Count == 0
			? null
			: HeatGrid.Build(points, art.Projection, mask: lower ? _masks.Lower : _masks.Upper);
		if (heat is not null)
			_heat[(_heatMode, second, lower)] = heat;
		return heat;
	}

	/// <summary>Deaths in the strategy's rounds over the last few seconds, newest brightest.</summary>
	private IReadOnlyList<(Vector3, Team, float)> DeathsNow()
	{
		if (_strategy is not { } strategy || _plan is null)
			return [];
		var now = (float)_position;
		return strategy.Rounds
			.SelectMany(r => r.Deaths ?? [])
			.Where(d => d.Seconds <= now && d.Seconds > now - DeathSeconds)
			.Select(d => (d.Position, d.Team, 0.25f + 0.65f * (1 - (now - d.Seconds) / DeathSeconds)))
			.ToList();
	}

	/// <summary>The part of the radar the strategy's rounds span, with a margin.</summary>
	private RectF ViewOf(Strategy strategy, TacticRecording? response)
	{
		if (_art is not { } art)
			return new RectF(0, 0, MapProjection.ImageSize, MapProjection.ImageSize);

		var map = art.Projection;
		float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
		foreach (var role in strategy.Plan.Recording.Roles.Concat(response?.Roles ?? []))
		{
			for (var i = 0; i < role.X.Length; i++)
			{
				if (float.IsNaN(role.X[i]))
					continue;
				var (px, py) = map.ToImage(role.X[i], role.Y[i]);
				minX = Math.Min(minX, px);
				maxX = Math.Max(maxX, px);
				minY = Math.Min(minY, py);
				maxY = Math.Max(maxY, py);
			}
		}

		foreach (var u in strategy.Plan.Recording.Utility)
		{
			var (px, py) = map.ToImage(u.Position.X, u.Position.Y);
			minX = Math.Min(minX, px);
			maxX = Math.Max(maxX, px);
			minY = Math.Min(minY, py);
			maxY = Math.Max(maxY, py);
		}

		if (minX > maxX)
			return new RectF(0, 0, MapProjection.ImageSize, MapProjection.ImageSize);
		var view = new RectF(minX, minY, maxX - minX, maxY - minY);
		var span = Math.Max(Math.Max(view.Width, view.Height) * 1.15f, MinViewUnits / map.Scale);
		var width = Math.Max(view.Width * 1.15f, span * 0.6f);
		var height = Math.Max(view.Height * 1.15f, span * 0.6f);
		return new RectF(view.Center.X - width / 2, view.Center.Y - height / 2, width, height);
	}

	private bool Advance(double elapsed)
	{
		var next = _position + elapsed * _speed;
		Position = next;
		return next < MaxPosition;
	}

	private void TogglePlay()
	{
		if (_plan is null)
			return;
		if (IsPlaying)
		{
			_playback.Stop();
			return;
		}

		if (_position >= MaxPosition - 0.05)
			Position = 0;
		_playback.Start();
	}

	private void SelectSpeed(SpeedOption option)
	{
		foreach (var s in Speeds)
			s.IsSelected = s == option;
		_speed = option.Value;
	}

	private void SelectSide(ChoiceOption option)
	{
		foreach (var s in Sides)
			s.IsSelected = s == option;
		_side = (Team)option.Value!.Value;
		_settings.Set(SideKey, _side == Team.CounterTerrorist ? "ct" : "t");
		_strategy = null;
		HeatModes = HeatOptions();
		OnPropertyChanged(nameof(HeatModes));
		OnPropertyChanged(nameof(ResponseToggleText));
		MainThread.BeginInvokeOnMainThread(async () => await LoadAsync(++_refresh));
	}

	private void SelectBuy(ChoiceOption option)
	{
		foreach (var b in Buys)
			b.IsSelected = b == option;
		_buy = option.Value is { } v ? (BuyType)v : null;
		_settings.Set(BuyKey, _buy?.ToString() ?? "all");
		_strategy = null;
		MainThread.BeginInvokeOnMainThread(async () => await LoadAsync(++_refresh));
	}

	/// <summary>Saves the plan as the tactics builder's recording (JSON), which the Trainer's tactic command reads.</summary>
	private async Task ExportAsync()
	{
		if (_strategy is not { } strategy)
			return;

		var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Gloria", "Plans");
		Directory.CreateDirectory(folder);
		var name = string.Concat($"{strategy.Plan.Recording.Map} {SideName(_side)} {_selectedRow?.Name ?? strategy.Name}".Select(c => char.IsLetterOrDigit(c) ? c : '-'));
		var path = Path.Combine(folder, $"{name}.json");
		await File.WriteAllTextAsync(path, JsonSerializer.Serialize(strategy.Plan.Recording, PlanJson));
		ExportStatus = $"Saved to {path}";
	}

	private static string SideName(Team side) => side == Team.CounterTerrorist ? "CT" : "T";

	private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
}

/// <summary>What the Strategies map's heat layer shows.</summary>
public enum HeatMode
{
	Off,

	/// <summary>Where the strategy's side stood in the rounds it won.</summary>
	Ours,

	/// <summary>Where the other side stood in all of the strategy's rounds.</summary>
	Theirs,
}
