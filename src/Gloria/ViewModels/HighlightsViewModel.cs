using System.Collections.ObjectModel;
using System.Windows.Input;
using Gloria.Core.Game;
using Gloria.Core.Highlights;
using Gloria.Data;
using Gloria.Data.Entities;
using Gloria.Data.Queries;
using Gloria.Services;

namespace Gloria.ViewModels;

/// <summary>One highlight in the list, or in the queue to record. Tap to mark it for recording.</summary>
public sealed class HighlightItem(HighlightRow row, Color playerColor, bool canRecord, HighlightsViewModel owner) : ObservableObject
{
	private bool _marked;
	private int _position;
	private string _rank = "";

	public HighlightRow Row { get; } = row;

	public string Key => Row.Key;

	/// <summary>Its place in the list as filtered, from 1.</summary>
	public string Rank { get => _rank; set => Set(ref _rank, value); }

	public Color PlayerColor { get; } = playerColor;

	/// <summary>Whether the demo file is still where it was imported from; recording needs it.</summary>
	public bool CanRecord { get; } = canRecord;

	public double Opacity => CanRecord ? 1 : 0.5;

	public string Hint => CanRecord ? "Mark to add it to the clip" : "The demo file is no longer where it was imported from, so this can't be recorded.";

	public string Badge => Row.Kind switch
	{
		HighlightKind.Ace => "ACE",
		HighlightKind.MultiFrag => $"{Row.Score.Kills}K",
		_ => "FLICK",
	};

	public Color BadgeColor => Row.Kind switch
	{
		HighlightKind.Ace => Display.Warn,
		HighlightKind.MultiFrag => Display.Accent,
		_ => Display.Bullet,
	};

	/// <summary>"412 damage in 2.1 s", or "38° in 0.18 s · headshot" for a flick.</summary>
	public string Title
	{
		get
		{
			var s = Row.Score;
			if (Row.Kind == HighlightKind.Flick)
				return $"{s.FlickDegrees:0}° flick in {s.FlickSeconds:0.00} s" + (s.Headshots > 0 ? " · headshot" : "") + (Row.OpponentName is { } o ? $" · {o}" : "");

			var kills = Row.Kind == HighlightKind.Ace ? "Ace" : $"{s.Kills} kills";
			var damage = s.Damage > 0 ? $" · {s.Damage} damage in {s.SpanSeconds:0.0} s" : $" in {s.SpanSeconds:0.0} s";
			var headshots = s.Headshots > 0 ? $" · {s.Headshots} HS" : "";
			return kills + damage + headshots;
		}
	}

	/// <summary>Damage per second of a multi-frag, a flick's degrees per second.</summary>
	public string Speed => Row.Kind == HighlightKind.Flick ? $"{Row.Score.FlickSpeed:0}°/s" : Row.Score.Damage > 0 ? $"{Row.Score.DamagePerSecond:0} dmg/s" : "";

	public string Detail => $"{Row.PlayerName} · {Row.MapName} · Round {Row.Round} · {Display.ShortDate(Row.PlayedAt)} · {string.Join(", ", Row.Weapons.Take(3).Select(Display.Weapon))}";

	/// <summary>What the movie's list of left-out highlights calls it.</summary>
	public string Name => $"{Badge} {Row.PlayerName}, {Row.MapName} round {Row.Round}";

	public string Length => $"{Row.ClipSeconds:0.0} s";

	public bool IsMarked
	{
		get => _marked;
		set
		{
			if (Set(ref _marked, value))
			{
				OnPropertyChanged(nameof(Background));
				OnPropertyChanged(nameof(Check));
				OnPropertyChanged(nameof(CheckColor));
			}
		}
	}

	public Color Background => IsMarked ? Display.AccentSofter : Colors.Transparent;

	public string Check => IsMarked ? "✓" : "";

	public Color CheckColor => IsMarked ? Display.Accent : Display.LineStrong;

	/// <summary>Its place in the queue, from 1.</summary>
	public int Position { get => _position; set { if (Set(ref _position, value)) OnPropertyChanged(nameof(PositionText)); } }

	public string PositionText => $"{Position}";

	public string ToggleDescription => $"Mark {Name}";

	public ICommand Toggle => field ??= new Command(() => owner.ToggleMark(this));

	public ICommand Open => field ??= new Command(async () => await owner.OpenAsync(this));

	public ICommand MoveUp => field ??= new Command(() => owner.Move(this, -1));

	public ICommand MoveDown => field ??= new Command(() => owner.Move(this, 1));

	public ICommand Remove => field ??= new Command(() => owner.ToggleMark(this));
}

/// <summary>
/// Highlights: every ace, multi-frag and flick shot of the viewed player, and of tracked profiles added the way
/// Progress adds them, ranked best first. Marked highlights form a queue that "Record clip" records from their demos
/// in CS2 and joins into one movie (<see cref="HighlightReel"/>).
/// </summary>
public sealed class HighlightsViewModel : ObservableObject
{
	private const string PeriodKey = "highlights-period";
	private const string PlayersKey = "highlights-players";
	private const string KindsKey = "highlights-kinds";

	// Rows shown at once; "Show more" adds this many.
	private const int PageSize = 100;

	private readonly GloriaReadModel _readModel;
	private readonly ProfileState _profiles;
	private readonly AppSettings _settings;
	private readonly ClipOptionsDialog _clipOptions;
	private readonly ComparedPlayers _compared;
	private readonly List<string> _queue = [];
	private readonly Dictionary<string, HighlightItem> _items = [];

	// Marked highlights by key, kept when another period or player list hides them.
	private readonly Dictionary<string, HighlightItem> _marked = [];
	private List<HighlightItem> _all = [];
	private int? _period;
	private int _mapIndex;
	private int _shown = PageSize;
	private string _subtitle = "";
	private string _emptyText = "";
	private string _moreText = "";
	private bool _hasData;
	private bool _hasMore;
	private bool _canAdd;
	private bool _isMulti;
	private int _refresh;

	public HighlightsViewModel(GloriaReadModel readModel, ProfileState profiles, AppSettings settings, ImportQueue queue, ClipOptionsDialog clipOptions, HighlightReel reel)
	{
		_readModel = readModel;
		_profiles = profiles;
		_settings = settings;
		_clipOptions = clipOptions;
		Reel = reel;
		_period = ChoiceOption.LoadPeriod(_settings, PeriodKey, fallback: null);
		_compared = new ComparedPlayers(settings, profiles, PlayersKey);
		Periods = ChoiceOption.Periods([20, 50, null], _period, SelectPeriod);

		var kinds = (_settings.Get(KindsKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
		Kinds =
		[
			new ChoiceOption("Multi frags", (int)HighlightKind.MultiFrag, ToggleKind),
			new ChoiceOption("Aces", (int)HighlightKind.Ace, ToggleKind),
			new ChoiceOption("Flick shots", (int)HighlightKind.Flick, ToggleKind),
		];
		foreach (var kind in Kinds)
			kind.IsSelected = kinds.Length == 0 || kinds.Contains(((HighlightKind)kind.Value!).ToString());

		AddCommand = new Command(async () =>
		{
			if (await _compared.AskToAddAsync())
				await RefreshAsync();
		});
		ClearQueueCommand = new Command(ClearQueue);
		RecordCommand = new Command(async () => await RecordAsync());
		ShowMoreCommand = new Command(() =>
		{
			_shown += PageSize;
			ApplyFilters();
		});
		_profiles.CurrentChanged += (_, _) => Page.Request();
		_profiles.Profiles.CollectionChanged += (_, _) => Page.Request();
		queue.DemoImported += (_, _) => Page.Request();
		Reel.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName == nameof(HighlightReel.IsRecording))
				QueueChanged();
		};
	}

	public HighlightReel Reel { get; }

	public IReadOnlyList<ChoiceOption> Periods { get; }

	/// <summary>Multi frags, aces and flick shots; each can be on or off.</summary>
	public IReadOnlyList<ChoiceOption> Kinds { get; }

	public ObservableCollection<PlayerChip> Players { get; } = [];

	public ICommand AddCommand { get; }

	public bool CanAdd { get => _canAdd; private set => Set(ref _canAdd, value); }

	public bool IsMulti { get => _isMulti; private set => Set(ref _isMulti, value); }

	public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

	public ObservableCollection<string> MapOptions { get; } = ["All maps"];

	public int MapIndex
	{
		get => _mapIndex;
		set
		{
			if (!Set(ref _mapIndex, value))
				return;
			_shown = PageSize;
			MainThread.BeginInvokeOnMainThread(ApplyFilters);
		}
	}

	/// <summary>The highlights that pass the filters, best first, up to the rows shown.</summary>
	public ObservableCollection<HighlightItem> Rows { get; } = [];

	/// <summary>The marked highlights, in the order they will play.</summary>
	public ObservableCollection<HighlightItem> Queue { get; } = [];

	public bool HasQueue => Queue.Count > 0;

	public bool IsQueueEmpty => !HasQueue;

	public string QueueSummary => Queue.Count == 0
		? "Tap highlights to mark them. They play in the order you mark them."
		: $"{(Queue.Count == 1 ? "1 highlight" : $"{Queue.Count} highlights")} · {Queue.Sum(q => q.Row.ClipSeconds):0} s"
		  + $" from {(Queue.Select(q => q.Row.DemoId).Distinct().Count() is var d && d == 1 ? "1 demo" : $"{d} demos")}";

	public bool CanRecord => HasQueue && Reel.IsInstalled && !Reel.IsRecording;

	public string RecordHint => !Reel.IsInstalled ? "CS2 isn't installed in a Steam library."
		: Reel.IsRecording ? "Highlights are being recorded."
		: !HasQueue ? "Mark highlights to record first."
		: "Records each marked highlight from its demo in CS2, first person on the player, and joins them into one video in Videos\\Gloria. "
		  + "You choose what is on screen first. CS2 runs through HLAE in insecure mode (no VAC) for it, so a running CS2 is restarted.";

	public ICommand ClearQueueCommand { get; }

	public ICommand RecordCommand { get; }

	public ICommand ShowMoreCommand { get; }

	public bool HasMore { get => _hasMore; private set => Set(ref _hasMore, value); }

	public string MoreText { get => _moreText; private set => Set(ref _moreText, value); }

	public bool HasData { get => _hasData; private set { if (Set(ref _hasData, value)) OnPropertyChanged(nameof(IsEmpty)); } }

	public bool IsEmpty => !HasData;

	public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }

	public string Explanation =>
		$"A multi frag is kills at most {HighlightThresholds.ChainGapSeconds:0} s apart. More kills rank higher; with as many kills, more damage per second "
		+ "from the first hit on a victim to the last kill ranks higher. Damage counts from duels the player fought, so a grenade on someone they never shot at is left out. "
		+ $"A flick shot is a kill whose first shot hit after turning {HighlightThresholds.MinFlickDegrees:0}° or more in {HighlightThresholds.MaxFlickSeconds:0.00} s or less without going past; faster ranks higher.";

	public VisibleRefresh Page => field ??= new(RefreshAsync);

	public async Task RefreshAsync()
	{
		if (_profiles.Current is not { } profile)
			return;

		var refresh = ++_refresh;
		var players = _compared.Select(profile);
		CanAdd = _compared.CanAdd;
		var data = await Task.WhenAll(players.Select(p => _readModel.HighlightsAsync(p.SteamId, _period)));
		if (refresh != _refresh)
			return;

		IsMulti = players.Count > 1;
		_compared.FillChips(Players, players, i => Count(data[i].Count), RefreshAsync);

		var period = _period is { } n ? (IsMulti ? $"each one's last {n} demos" : $"last {n} demos") : (IsMulti ? "all their demos" : "all demos");
		Subtitle = IsMulti ? $"{players.Count} players · {period}" : $"{profile.Name} · {Count(data[0].Count)} · {period}";

		// Every player's highlights in one ranking; a demo file is looked up once.
		var files = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
		bool Exists(string? file) => file is not null && (files.TryGetValue(file, out var e) ? e : files[file] = File.Exists(file));
		var rows = data
			.SelectMany((list, i) => list.Select(r => (Row: r, Color: Display.SeriesColors[i])))
			.OrderBy(r => r.Row.Score, HighlightScore.BestFirst)
			.ThenByDescending(r => r.Row.PlayedAt)
			.ToList();
		_items.Clear();
		_all = [];
		foreach (var (row, color) in rows)
		{
			if (_items.ContainsKey(row.Key))
				continue;
			var item = new HighlightItem(row, color, Exists(row.DemoFile), this);
			_items[row.Key] = item;
			_all.Add(item);
		}

		var map = MapIndex > 0 && MapIndex < MapOptions.Count ? MapOptions[MapIndex] : null;
		MapOptions.Clear();
		MapOptions.Add("All maps");
		foreach (var m in _all.Select(i => i.Row.MapName).Distinct().Order(StringComparer.OrdinalIgnoreCase))
			MapOptions.Add(m);
		_mapIndex = map is null ? 0 : Math.Max(0, MapOptions.IndexOf(map));
		OnPropertyChanged(nameof(MapIndex));

		HasData = _all.Count > 0;
		EmptyText = "No highlights yet. Aces and multi frags need demos imported with round replays; re-analyze older demos on the Overview page.";
		RebuildQueue();
		ApplyFilters();
	}

	public void ToggleMark(HighlightItem item)
	{
		if (Reel.IsRecording)
			return;
		if (_queue.Remove(item.Key))
		{
			RebuildQueue();
			return;
		}

		if (!item.CanRecord)
			return;
		_queue.Add(item.Key);
		_marked[item.Key] = item;
		RebuildQueue();
	}

	public void Move(HighlightItem item, int by)
	{
		var i = _queue.IndexOf(item.Key);
		var j = i + by;
		if (Reel.IsRecording || i < 0 || j < 0 || j >= _queue.Count)
			return;
		(_queue[i], _queue[j]) = (_queue[j], _queue[i]);
		RebuildQueue();
	}

	public async Task OpenAsync(HighlightItem item)
	{
		var row = item.Row;
		await Shell.Current.GoToAsync(row.EncounterId is { } id
			? $"encounter?id={id}"
			: $"match?demo={row.DemoId}&round={row.Round}&tick={row.FirstKillTick}");
	}

	/// <summary>Marks the first <paramref name="count"/> recordable rows shown (GLORIA_HIGHLIGHTS_MARK).</summary>
	public void MarkFirst(int count)
	{
		foreach (var item in Rows.Where(r => r.CanRecord && !r.IsMarked).Take(count).ToList())
			ToggleMark(item);
	}

	private void ClearQueue()
	{
		if (Reel.IsRecording)
			return;
		_queue.Clear();
		_marked.Clear();
		RebuildQueue();
	}

	/// <summary>
	/// The queue from the marked keys, with the rows of the latest refresh. A marked highlight the list no longer shows
	/// (another period, a player removed) stays in the queue.
	/// </summary>
	private void RebuildQueue()
	{
		foreach (var key in _queue)
		{
			if (_items.TryGetValue(key, out var fresh))
				_marked[key] = fresh;
		}

		foreach (var key in _marked.Keys.Except(_queue).ToList())
			_marked.Remove(key);
		foreach (var item in _all)
			item.IsMarked = false;
		Queue.Clear();
		for (var i = 0; i < _queue.Count; i++)
		{
			var item = _marked[_queue[i]];
			item.IsMarked = true;
			item.Position = i + 1;
			Queue.Add(item);
		}

		QueueChanged();
	}

	private void QueueChanged()
	{
		OnPropertyChanged(nameof(HasQueue));
		OnPropertyChanged(nameof(IsQueueEmpty));
		OnPropertyChanged(nameof(QueueSummary));
		OnPropertyChanged(nameof(CanRecord));
		OnPropertyChanged(nameof(RecordHint));
	}

	private void ApplyFilters()
	{
		var map = MapIndex > 0 && MapIndex < MapOptions.Count ? MapOptions[MapIndex] : null;
		var kinds = Kinds.Where(k => k.IsSelected).Select(k => (HighlightKind)k.Value!).ToHashSet();
		var shown = _all.Where(i => kinds.Contains(i.Row.Kind) && (map is null || i.Row.MapName == map)).ToList();
		Rows.Clear();
		foreach (var item in shown.Take(_shown))
		{
			item.Rank = $"{Rows.Count + 1}";
			Rows.Add(item);
		}
		HasMore = shown.Count > _shown;
		MoreText = $"Show more ({shown.Count - Math.Min(_shown, shown.Count)} left)";
	}

	private async Task RecordAsync()
	{
		if (!CanRecord)
			return;

		// What is on screen is chosen first, as for a single clip; cancelling there records nothing.
		if (await _clipOptions.AskAsync() is not { } look)
			return;

		var items = Queue.Where(q => q.CanRecord).ToList();
		var takes = items
			.Select(q => new ClipRequest(q.Row.DemoFile!, q.Row.ClipStartTick, q.Row.ClipEndTick, q.Row.TickRate, q.Row.PlayerName, q.Row.PlayerSteamId, q.Name) { Look = look })
			.ToList();
		var name = ClipCommands.FileName($"Highlights {DateTime.Now:yyyy-MM-dd HH.mm}");
		await Reel.StartAsync(takes, items.Select(q => q.Name).ToList(), name);
	}

	private void ToggleKind(ChoiceOption option)
	{
		option.IsSelected = !option.IsSelected;
		// One kind stays on: with none the list would just be empty.
		if (Kinds.All(k => !k.IsSelected))
			option.IsSelected = true;
		_settings.Set(KindsKey, string.Join(',', Kinds.Where(k => k.IsSelected).Select(k => ((HighlightKind)k.Value!).ToString())));
		_shown = PageSize;
		ApplyFilters();
	}

	private static string Count(int n) => n == 1 ? "1 highlight" : $"{n:N0} highlights";

	private async void SelectPeriod(ChoiceOption option)
	{
		foreach (var p in Periods)
			p.IsSelected = p == option;
		_period = option.Value;
		ChoiceOption.SavePeriod(_settings, PeriodKey, option.Value);
		await RefreshAsync();
	}
}
