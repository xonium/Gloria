using System.Collections.ObjectModel;
using System.Numerics;
using System.Windows.Input;
using Gloria.Core.Ingestion;
using Gloria.Core.Maps;
using Gloria.Core.OffAngles;
using Gloria.Data;
using Gloria.Data.Queries;
using Gloria.Graphics;
using Gloria.Services;

namespace Gloria.ViewModels;

/// <summary>One of the player's matches on the map, or all of them (<see cref="DemoId"/> null); tap to show its kills.</summary>
public sealed class OffAngleMatchRow(int? demoId, string date, string kills, string score, Color scoreColor, string rare, string lookingAway, Action<OffAngleMatchRow> select)
	: ObservableObject
{
	private bool _selected;

	public int? DemoId { get; } = demoId;

	public string Date { get; } = date;

	public string Kills { get; } = kills;

	public string Score { get; } = score;

	public Color ScoreColor { get; } = scoreColor;

	public string Rare { get; } = rare;

	public string LookingAway { get; } = lookingAway;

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

/// <summary>One of the player's kills: tap to mark it on the map, or open it in the match's replay.</summary>
public sealed class OffAngleFragRow(FragScore score, string when, string victim, Action<OffAngleFragRow> select) : ObservableObject
{
	private bool _selected;

	public FragScore Score { get; } = score;

	public Frag Frag => Score.Frag;

	/// <summary>"Round 7", or the date and round when the list spans matches.</summary>
	public string When { get; } = when;

	public string Side => Frag.Side == Team.CounterTerrorist ? "CT" : "T";

	public Color SideColor => RoundMapDrawable.TeamColor(Frag.Side);

	public string Weapon => Display.Weapon(Frag.Weapon) + (Frag.Headshot ? " · HS" : "");

	public string Victim { get; } = victim;

	public string Rarity => $"{Score.Rarity * 100:0}";

	public Color RarityColor => OffAngleMapDrawable.RarityColor(Score.Rarity);

	public string Nearby => Score.Nearby switch
	{
		0 => "none",
		1 => "1 kill",
		var n => $"{n} kills",
	};

	public string Turn => Frag.VictimTurn is { } t ? $"{t:0}°" : "—";

	public Color TurnColor => Frag.VictimLookingAway == true ? Display.Warn : Display.Text2;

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

	public ICommand Open => field ??= new Command(async () =>
		await Shell.Current.GoToAsync($"match?demo={Frag.Demo}&round={Frag.Round}&tick={Frag.Tick}"));
}

/// <summary>
/// Off angles: a heat map of where every kill on a map was made from, side by side, and how rare the spots of the
/// viewed player's kills were. Every imported demo counts, whoever is in it; a kill is scored without its own demo
/// and without its killer's other kills (<see cref="FragDensity"/>).
/// </summary>
public sealed class OffAnglesViewModel : ObservableObject
{
	private const string MapKey = "offangles-map";
	private const string SideKey = "offangles-side";
	// How many kills the "All matches" list shows, rarest first.
	private const int RarestShown = 25;
	// The view shows at least this much of the world across, as the round replay's does.
	private const float MinViewUnits = 3000;

	private readonly GloriaReadModel _readModel;
	private readonly ProfileState _profiles;
	private readonly AppSettings _settings;
	private readonly GameArt _gameArt;
	private readonly Dictionary<(Team, bool), (HeatGrid Heat, RectF View)> _heat = [];
	private IReadOnlyList<OffAngleMap> _maps = [];
	private OffAngleData? _data;
	private MapArt? _art;
	private (float[]? Upper, float[]? Lower) _masks;
	private Team _side;
	private bool _lower;
	private int? _demoId;
	private Frag? _highlight;
	private int _selectedMapIndex = -1;
	private int _refresh;
	private bool _hasData;
	private bool _isLoading;
	private string _subtitle = "";
	private string _emptyText = "";
	private string _confidence = "";
	private string _listTitle = "";
	private string _score = "—";
	private string _scoreSub = "";
	private string _rare = "—";
	private string _rareSub = "";
	private string _lookingAway = "—";
	private string _lookingAwaySub = "";
	private OffAngleMapDrawable _map = new();

	public OffAnglesViewModel(GloriaReadModel readModel, ProfileState profiles, AppSettings settings, GameArt gameArt, ImportQueue queue)
	{
		_readModel = readModel;
		_profiles = profiles;
		_settings = settings;
		_gameArt = gameArt;
		_side = settings.Get(SideKey) == "ct" ? Team.CounterTerrorist : Team.Terrorist;
		Sides =
		[
			new ChoiceOption("T side", (int)Team.Terrorist, SelectSide) { IsSelected = _side == Team.Terrorist },
			new ChoiceOption("CT side", (int)Team.CounterTerrorist, SelectSide) { IsSelected = _side == Team.CounterTerrorist },
		];
		ToggleLevelCommand = new Command(() =>
		{
			_lower = !_lower;
			OnPropertyChanged(nameof(LevelText));
			BuildMap();
		});
		_profiles.CurrentChanged += (_, _) => Page.Request();
		queue.DemoImported += (_, _) => Page.Request();
	}

	public IReadOnlyList<ChoiceOption> Sides { get; }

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
			MainThread.BeginInvokeOnMainThread(async () => await LoadMapAsync(++_refresh));
		}
	}

	public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

	/// <summary>Why the rarities may be rough: few kills for the side, or demos without positions.</summary>
	public string Confidence
	{
		get => _confidence;
		private set
		{
			if (Set(ref _confidence, value))
				OnPropertyChanged(nameof(HasConfidence));
		}
	}

	public bool HasConfidence => Confidence != "";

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

	/// <summary>A new drawable per change, so the GraphicsView redraws.</summary>
	public OffAngleMapDrawable Map { get => _map; private set => Set(ref _map, value); }

	public bool HasLevels => _art?.Lower is not null;

	public string LevelText => _lower ? "Show upper level" : "Show lower level";

	public ICommand ToggleLevelCommand { get; }

	public string Score { get => _score; private set => Set(ref _score, value); }

	public string ScoreSub { get => _scoreSub; private set => Set(ref _scoreSub, value); }

	public string Rare { get => _rare; private set => Set(ref _rare, value); }

	public string RareSub { get => _rareSub; private set => Set(ref _rareSub, value); }

	public string LookingAway { get => _lookingAway; private set => Set(ref _lookingAway, value); }

	public string LookingAwaySub { get => _lookingAwaySub; private set => Set(ref _lookingAwaySub, value); }

	public ObservableCollection<OffAngleMatchRow> Matches { get; } = [];

	public string ListTitle { get => _listTitle; private set => Set(ref _listTitle, value); }

	public ObservableCollection<OffAngleFragRow> Frags { get; } = [];

	public bool HasNoFrags => Frags.Count == 0;

	public string Explanation =>
		"The heat map is where the side's kills on this map were made from, in every demo you imported, whoever made them. "
		+ "Each of your kills is scored by how rare its spot is: 90 means only a tenth of the side's kills came from spots as uncommon. "
		+ "A spot counts without the demo the kill is from and without the killer's other kills, so your own favourite spots don't make themselves common. "
		+ $"A box or a ledge is another spot than the floor beside it. Looking away: a second before they died, the victim faced {Frag.LookingAwayFrom:0}° or more away from where you were. "
		+ "Kills with grenades, knives and the Zeus aren't counted. A rare spot isn't always a good one: check how the round went.";

	/// <summary>Refreshes on imports and profile changes only while the page shows; it refreshes when it appears anyway.</summary>
	public VisibleRefresh Page => field ??= new(RefreshAsync);

	public async Task RefreshAsync()
	{
		if (_profiles.Current is null)
			return;

		var refresh = ++_refresh;
		var maps = await _readModel.OffAngleMapsAsync(_profiles.SteamId);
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
		if (maps.Count == 0)
		{
			HasData = false;
			EmptyText = "No demos yet. Import some on the Import page.";
			Subtitle = "";
			return;
		}

		await LoadMapAsync(refresh);
	}

	private async Task LoadMapAsync(int refresh)
	{
		if (_selectedMapIndex < 0 || _selectedMapIndex >= _maps.Count)
			return;

		var map = _maps[_selectedMapIndex].Map;
		var steamId = _profiles.SteamId;
		IsLoading = true;
		// Decoding the replays of a map's demos the first time takes a moment: off the UI thread.
		var data = await Task.Run(() => _readModel.OffAnglesAsync(steamId, map));
		var art = await _gameArt.MapAsync(map);
		var masks = art is null
			? default
			: (await _gameArt.MaskAsync(art, lower: false), art.Lower is null ? null : await _gameArt.MaskAsync(art, lower: true));
		if (refresh != _refresh)
			return;

		IsLoading = false;
		if (data.Map != _data?.Map)
		{
			_demoId = null;
			_lower = false;
			OnPropertyChanged(nameof(LevelText));
		}

		_data = data;
		_art = art;
		_masks = masks;
		_heat.Clear();
		_highlight = null;
		OnPropertyChanged(nameof(HasLevels));

		var kills = data.Density.Count(Team.Terrorist) + data.Density.Count(Team.CounterTerrorist);
		var mine = data.Matches.Sum(m => m.Frags.Count);
		HasData = true;
		Subtitle = $"{_profiles.Current?.Name} · {map} · your {Count(mine, "kill", "kills")} against {Count(kills, "kill", "kills")} from {Count(data.DemosWithReplays, "demo", "demos")}";
		EmptyText = "";
		BuildConfidence();
		if (_demoId is { } id && data.Matches.All(m => m.DemoId != id))
			_demoId = null;
		BuildMatches();
		BuildFrags();
		BuildMap();
	}

	private void BuildConfidence()
	{
		if (_data is not { } data)
			return;

		var notes = new List<string>();
		var n = data.Density.Count(_side);
		if (n < FragDensity.MinFrags)
			notes.Add($"Only {Count(n, "kill", "kills")} by the {SideName(_side)} side on this map so far, so the rarities are rough. Every demo you import adds about 70.");
		if (data.DemosWithoutReplays > 0)
			notes.Add($"{Count(data.DemosWithoutReplays, "demo was", "demos were")} imported before round replays and add nothing; re-analyze them on the Overview page.");
		Confidence = string.Join(" ", notes);
	}

	private void BuildMatches()
	{
		Matches.Clear();
		if (_data is not { } data)
			return;

		var all = data.Matches.SelectMany(m => m.Frags).ToList();
		Matches.Add(Row(null, "All matches", all, true));
		foreach (var m in data.Matches)
			Matches.Add(Row(m.DemoId, Display.ShortDate(m.PlayedAt), m.Frags, m.HasReplay));

		foreach (var row in Matches)
			row.IsSelected = row.DemoId == _demoId;

		OffAngleMatchRow Row(int? demoId, string date, IReadOnlyList<FragScore> frags, bool hasReplay)
		{
			double? score = frags.Count == 0 ? null : frags.Average(f => f.Rarity);
			var known = frags.Count(f => f.Frag.VictimTurn is not null);
			return new OffAngleMatchRow(
				demoId,
				date,
				hasReplay ? frags.Count.ToString() : "no replay",
				score is { } s ? $"{s * 100:0}" : "—",
				score is { } c ? OffAngleMapDrawable.RarityColor(c) : Display.Muted,
				frags.Count == 0 ? "—" : frags.Count(f => f.Rarity >= FragDensity.RareFrom).ToString(),
				known == 0 ? "—" : Display.Percent(frags.Count(f => f.Frag.VictimLookingAway == true), known),
				SelectMatch);
		}
	}

	private void BuildFrags()
	{
		Frags.Clear();
		if (_data is not { } data)
			return;

		var matches = data.Matches.Where(m => _demoId is null || m.DemoId == _demoId).ToList();
		var scored = matches.SelectMany(m => m.Frags).ToList();
		var dates = data.Matches.ToDictionary(m => m.DemoId, m => Display.ShortDate(m.PlayedAt));
		var shown = _demoId is null
			? scored.OrderByDescending(f => f.Rarity).Take(RarestShown).ToList()
			: scored;
		ListTitle = _demoId is null
			? $"Your rarest kills on {data.Map}"
			: $"Your kills in the match of {dates[_demoId.Value]}";
		foreach (var f in shown)
		{
			var when = _demoId is null ? $"{dates[f.Frag.Demo]} · round {f.Frag.Round}" : $"Round {f.Frag.Round}";
			Frags.Add(new OffAngleFragRow(f, when, data.Names.GetValueOrDefault(f.Frag.Victim, f.Frag.Victim.ToString()), SelectFrag));
		}

		OnPropertyChanged(nameof(HasNoFrags));
		Score = scored.Count == 0 ? "—" : $"{scored.Average(f => f.Rarity) * 100:0}";
		ScoreSub = scored.Count == 0 ? "no kills to score" : $"mean rarity of {Count(scored.Count, "kill", "kills")}";
		var rare = scored.Count(f => f.Rarity >= FragDensity.RareFrom);
		Rare = scored.Count == 0 ? "—" : rare.ToString();
		RareSub = scored.Count == 0 ? "" : $"{Display.Percent(rare, scored.Count)} from the rarest tenth of spots";
		var known = scored.Count(f => f.Frag.VictimTurn is not null);
		var away = scored.Count(f => f.Frag.VictimLookingAway == true);
		LookingAway = known == 0 ? "—" : Display.Percent(away, known);
		LookingAwaySub = known == 0 ? "" : $"{away} of {known} victims faced {Frag.LookingAwayFrom:0}°+ away a second before";
	}

	private void BuildMap()
	{
		if (_data is not { } data)
			return;

		if (_art is not { } art)
		{
			Map = new OffAngleMapDrawable { Message = $"No radar for {data.Map}." };
			return;
		}

		var projection = art.Projection;
		var lower = _lower && art.Lower is not null;
		bool OnLevel(Vector3 at) => art.Lower is null || projection.IsLower(at.Z) == lower;
		if (!_heat.TryGetValue((_side, lower), out var heat))
		{
			var side = data.Density.Frags(_side).Where(f => OnLevel(f.KillerAt)).ToList();
			heat = (
				HeatGrid.Build(side.Select(f => new Vector2(f.KillerAt.X, f.KillerAt.Y)), projection, mask: lower ? _masks.Lower : _masks.Upper),
				ViewOf(side, projection));
			_heat[(_side, lower)] = heat;
		}

		var frags = data.Matches
			.Where(m => _demoId is null || m.DemoId == _demoId)
			.SelectMany(m => m.Frags)
			.Where(f => f.Frag.Side == _side && OnLevel(f.Frag.KillerAt))
			.ToList();
		Map = new OffAngleMapDrawable
		{
			Art = art,
			Heat = heat.Heat,
			View = heat.View,
			Frags = frags,
			Highlight = _highlight,
			Lower = lower,
			Message = data.Density.Count(_side) == 0 ? $"No kills by the {SideName(_side)} side on {data.Map} yet." : "",
		};
	}

	/// <summary>The part of the radar the side's kills span, killers and victims, with a margin.</summary>
	private static RectF ViewOf(IReadOnlyList<Frag> frags, MapProjection map)
	{
		if (frags.Count == 0)
			return new RectF(0, 0, MapProjection.ImageSize, MapProjection.ImageSize);

		float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
		foreach (var f in frags)
		{
			foreach (var at in new[] { f.KillerAt, f.VictimAt })
			{
				var (px, py) = map.ToImage(at.X, at.Y);
				minX = Math.Min(minX, px);
				maxX = Math.Max(maxX, px);
				minY = Math.Min(minY, py);
				maxY = Math.Max(maxY, py);
			}
		}

		var view = new RectF(minX, minY, maxX - minX, maxY - minY);
		var span = Math.Max(Math.Max(view.Width, view.Height) * 1.1f, MinViewUnits / map.Scale);
		var width = Math.Max(view.Width * 1.1f, span * 0.6f);
		var height = Math.Max(view.Height * 1.1f, span * 0.6f);
		return new RectF(view.Center.X - width / 2, view.Center.Y - height / 2, width, height);
	}

	private void SelectMatch(OffAngleMatchRow row)
	{
		_demoId = row.DemoId;
		_highlight = null;
		foreach (var r in Matches)
			r.IsSelected = r == row;
		BuildFrags();
		BuildMap();
	}

	private void SelectFrag(OffAngleFragRow row)
	{
		var again = _highlight == row.Frag;
		_highlight = again ? null : row.Frag;
		foreach (var r in Frags)
			r.IsSelected = !again && r == row;

		if (!again)
		{
			if (row.Frag.Side != _side)
			{
				_side = row.Frag.Side;
				foreach (var s in Sides)
					s.IsSelected = s.Value == (int)_side;
				BuildConfidence();
			}

			if (_art is { Lower: not null } art && art.Projection.IsLower(row.Frag.KillerAt.Z) != _lower)
			{
				_lower = !_lower;
				OnPropertyChanged(nameof(LevelText));
			}
		}

		BuildMap();
	}

	private void SelectSide(ChoiceOption option)
	{
		foreach (var s in Sides)
			s.IsSelected = s == option;
		_side = (Team)option.Value!.Value;
		_settings.Set(SideKey, _side == Team.CounterTerrorist ? "ct" : "t");
		if (_highlight is { } h && h.Side != _side)
		{
			_highlight = null;
			foreach (var r in Frags)
				r.IsSelected = false;
		}

		BuildConfidence();
		BuildMap();
	}

	private static string SideName(Team side) => side == Team.CounterTerrorist ? "CT" : "T";

	private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";
}
