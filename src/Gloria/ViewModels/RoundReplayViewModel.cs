using System.Collections.ObjectModel;
using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Data.Queries;
using Gloria.Graphics;
using Gloria.Services;

namespace Gloria.ViewModels;

/// <summary>One player in the round replay's team list, updated as the replay plays.</summary>
public sealed class ReplayRosterRow(ulong steamId, string name, Color teamColor, bool viewed) : ObservableObject
{
	private bool _isAlive = true;
	private bool _hasBomb;
	private int _kills;

	public ulong SteamId { get; } = steamId;

	public string Name { get; } = name;

	public Color TeamColor { get; } = teamColor;

	public string FontFamily { get; } = viewed ? "OpenSansSemibold" : "OpenSansRegular";

	public Color NameColor { get; } = viewed ? Display.Text : Display.Text2;

	public HealthView Health { get; } = new();

	public WeaponView Weapon { get; } = new();

	public bool IsAlive
	{
		get => _isAlive;
		private set
		{
			if (Set(ref _isAlive, value))
				OnPropertyChanged(nameof(Opacity));
		}
	}

	public double Opacity => IsAlive ? 1 : 0.4;

	public bool HasBomb { get => _hasBomb; private set => Set(ref _hasBomb, value); }

	public int Kills
	{
		get => _kills;
		private set
		{
			if (Set(ref _kills, value))
				OnPropertyChanged(nameof(KillsText));
		}
	}

	public string KillsText => Kills switch { 0 => "", 1 => "1 kill", _ => $"{Kills} kills" };

	public void Update(int health, string? weapon, bool alive, bool hasBomb, int kills)
	{
		Health.Health = health;
		Weapon.Show(alive ? weapon : null);
		IsAlive = alive;
		HasBomb = hasBomb;
		Kills = kills;
	}
}

/// <summary>A kill, a plant or a smoke in the round's event list; tapping it jumps there.</summary>
public sealed class ReplayFeedItem(int tick, string time, string text, Color color, Action<ReplayFeedItem> seek) : ObservableObject
{
	private bool _isPast;

	public int Tick { get; } = tick;

	public string Time { get; } = time;

	public string Text { get; } = text;

	public Color Color { get; } = color;

	private Command? _seekCommand;

	public Command SeekCommand => _seekCommand ??= new Command(() => seek(this));

	/// <summary>Events still to come are dimmed.</summary>
	public bool IsPast
	{
		get => _isPast;
		set
		{
			if (Set(ref _isPast, value))
				OnPropertyChanged(nameof(Opacity));
		}
	}

	public double Opacity => IsPast ? 1 : 0.45;
}

/// <summary>
/// The Match page's round replay: the whole round on the radar, both teams' health and weapons, and the round's
/// events. <see cref="Position"/> is in seconds from the round start.
/// </summary>
public sealed class RoundReplayViewModel : ObservableObject
{
	private const double SeekLeadSeconds = 2;

	private readonly GloriaReadModel _readModel;
	private readonly GameArt _art;
	private readonly PlaybackClock _playback;
	private RoundReplay? _replay;
	private int _loads;
	private (int Demo, int Round)? _loaded;
	private string? _demoFile;
	private string? _viewedName;
	private string? _mapName;
	private int _roundNumber;
	private double _position;
	private double _maxPosition = 1;
	private double _speed = 2;
	private bool _isPlaying;
	private bool _hasReplay;
	private bool _hasLevels;
	private string _title = "Round replay";
	private string _clockText = "";
	private string _phaseText = "";
	private string _ctTitle = "CT";
	private string _tTitle = "T";

	public RoundReplayViewModel(GloriaReadModel readModel, GameArt art, Cs2Launcher cs2, ClipOptionsDialog clipOptions, ScenarioOptionsDialog scenarioOptions)
	{
		_readModel = readModel;
		_art = art;
		Watch = new WatchInGame(cs2, WatchRequest);
		Scenario = new ScenarioInGame(cs2, scenarioOptions, () => Task.FromResult(ScenarioNow()));
		Clip = new RecordClipInGame(cs2, clipOptions, ClipRequest);
		_playback = new PlaybackClock(Advance);
		_playback.RunningChanged += running => IsPlaying = running;
		PlayCommand = new Command(TogglePlay);
		StepBackCommand = new Command(() => Step(-1));
		StepForwardCommand = new Command(() => Step(1));
		ToggleLevelCommand = new Command(() =>
		{
			Map.Lower = !Map.Lower;
			OnPropertyChanged(nameof(LevelText));
			Redraw?.Invoke(this, EventArgs.Empty);
		});
		Speeds = [new SpeedOption(1, SelectSpeed), new SpeedOption(2, SelectSpeed) { IsSelected = true }, new SpeedOption(4, SelectSpeed), new SpeedOption(8, SelectSpeed)];
	}

	/// <summary>Raised when the map must repaint.</summary>
	public event EventHandler? Redraw;

	public RoundMapDrawable Map { get; } = new();

	public ObservableCollection<ReplayRosterRow> CtRoster { get; } = [];

	public ObservableCollection<ReplayRosterRow> TRoster { get; } = [];

	public ObservableCollection<ReplayFeedItem> Feed { get; } = [];

	public ObservableCollection<SpeedOption> Speeds { get; }

	public Command PlayCommand { get; }

	public Command StepBackCommand { get; }

	public Command StepForwardCommand { get; }

	public Command ToggleLevelCommand { get; }

	public string Title { get => _title; private set => Set(ref _title, value); }

	public string ClockText { get => _clockText; private set => Set(ref _clockText, value); }

	public string PhaseText { get => _phaseText; private set => Set(ref _phaseText, value); }

	public string CtTitle { get => _ctTitle; private set => Set(ref _ctTitle, value); }

	public string TTitle { get => _tTitle; private set => Set(ref _tTitle, value); }

	public bool HasReplay { get => _hasReplay; private set => Set(ref _hasReplay, value); }

	public bool HasLevels { get => _hasLevels; private set => Set(ref _hasLevels, value); }

	public string LevelText => Map.Lower ? "Show upper level" : "Show lower level";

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

	public double MaxPosition { get => _maxPosition; private set => Set(ref _maxPosition, value); }

	/// <summary>Seconds from the round start, fractional while playing.</summary>
	public double Position
	{
		get => _position;
		set
		{
			if (Set(ref _position, Math.Clamp(value, 0, MaxPosition)))
				UpdateFrame();
		}
	}

	public void Stop() => _playback.Stop();

	/// <summary>Opens the demo in CS2 at the replay's position, following the viewed player.</summary>
	public WatchInGame Watch { get; }

	/// <summary>The replay's current tick, kept inside the round.</summary>
	private DemoWatchRequest? WatchRequest() => _replay is { } replay && _demoFile is { } file
		? new DemoWatchRequest(file, Core.Game.DemoWatch.StartTick(replay.StartTick + Position * replay.TickRate, replay.TickRate, replay.StartTick), _viewedName)
		: null;

	/// <summary>Records ten seconds from the replay's position to a video.</summary>
	public RecordClipInGame Clip { get; }

	private ClipRequest? ClipRequest()
	{
		if (_replay is not { } replay || _demoFile is not { } file)
			return null;

		var tick = replay.StartTick + Position * replay.TickRate;
		var (start, end) = Core.Game.ClipCommands.MomentRange(tick, replay.TickRate, replay.StartTick, replay.EndTick);
		var clock = TimeSpan.FromSeconds(Math.Max(0, (start - replay.FreezeEndTick) / (double)Math.Max(replay.TickRate, 1)));
		var name = Core.Game.ClipCommands.FileName($"{_mapName} r{_roundNumber} {_viewedName} {clock:m\\.ss}");
		return new ClipRequest(file, start, end, replay.TickRate, _viewedName, Map.ViewedSteamId, name);
	}

	/// <summary>Sets up the replay's position on a practice server in CS2.</summary>
	public ScenarioInGame Scenario { get; }

	private Core.Game.Scenario? ScenarioNow() => _replay is { } replay && _mapName is { } map
		? Core.Game.Scenario.From(replay, map, replay.StartTick + Position * replay.TickRate, Map.ViewedSteamId)
		: null;

	/// <param name="title">"Round 4 · CT side · won".</param>
	/// <param name="startTick">A demo tick to start at (a little before it), instead of the freeze end.</param>
	public async Task LoadAsync(int demoId, int roundNumber, string title, ulong viewedSteamId, int? startTick = null)
	{
		Title = $"Replay · {title}";
		// The match reloads when the page reappears; keep the replay where it was.
		if (_loaded == (demoId, roundNumber))
		{
			if (startTick is { } tick && _replay is { } loaded)
			{
				Stop();
				Position = loaded.Seconds(tick - loaded.StartTick) - SeekLeadSeconds;
			}

			return;
		}

		var load = ++_loads;
		Stop();
		RoundReplayDetail? detail;
		MapArt? art;
		string? error = null;
		try
		{
			detail = await _readModel.RoundReplayAsync(demoId, roundNumber);
			art = detail is null ? null : await _art.MapAsync(detail.MapName);
		}
		catch (Exception ex)
		{
			detail = null;
			art = null;
			error = $"Couldn't load the replay: {ex.Message}";
		}

		if (load != _loads)
			return;

		_loaded = detail is null ? null : (demoId, roundNumber);
		_demoFile = detail?.DemoFile;
		_viewedName = detail?.Names.GetValueOrDefault(viewedSteamId);
		Watch.Reset(detail?.Replay is null ? null : detail.DemoFile);
		Clip.Reset(detail?.Replay is null ? null : detail.DemoFile);
		_roundNumber = roundNumber;
		_mapName = detail?.MapName;
		Scenario.Reset(detail?.Replay is not null);

		_replay = detail?.Replay;
		Map.Replay = _replay;
		Map.Art = art;
		Map.Names = detail?.Names ?? new Dictionary<ulong, string>();
		Map.ViewedSteamId = viewedSteamId;
		Map.Message = detail switch
		{
			null when error is not null => error,
			null => "This round wasn't found.",
			{ Replay: null, FileAvailable: true } => "Re-analyze this demo on the Overview page to see the round replay.",
			{ Replay: null } => "This demo was imported before round replays, and its file is no longer where it was imported from, so it can't be re-analyzed.",
			_ when art is null => $"No radar for {detail.MapName}.",
			_ => "",
		};
		HasReplay = _replay is not null && art is not null;
		HasLevels = HasReplay && art?.Lower is not null;

		CtRoster.Clear();
		TRoster.Clear();
		Feed.Clear();
		if (_replay is not { } replay || art is null)
		{
			ClockText = "";
			PhaseText = "";
			Redraw?.Invoke(this, EventArgs.Empty);
			return;
		}

		string Name(ulong? id) => id is { } s ? Map.Names.GetValueOrDefault(s, s.ToString()) : "";
		foreach (var p in replay.Players)
		{
			var row = new ReplayRosterRow(p.SteamId, Name(p.SteamId), RoundMapDrawable.TeamColor(p.Team), p.SteamId == viewedSteamId);
			(p.Team == Team.CounterTerrorist ? CtRoster : TRoster).Add(row);
		}

		BuildFeed(replay, Name);

		// Start on the level the viewed player is on.
		var freezeEnd = (int)replay.SampleOf(replay.FreezeEndTick);
		var viewed = replay.Players.FirstOrDefault(p => p.SteamId == viewedSteamId);
		Map.Lower = art.Lower is not null && viewed is not null && art.Projection.IsLower(viewed.Z[freezeEnd]);
		OnPropertyChanged(nameof(LevelText));

		MaxPosition = Math.Max(replay.Seconds(replay.LastTick - replay.StartTick), 0.1);
		_position = -1;
		Position = startTick is { } start
			? replay.Seconds(start - replay.StartTick) - SeekLeadSeconds
			: replay.Seconds(replay.FreezeEndTick - replay.StartTick);
	}

	private void BuildFeed(RoundReplay replay, Func<ulong?, string> name)
	{
		var items = new List<(int Tick, string Text, Color Color)>();
		Team TeamOf(ulong? id) => replay.Players.FirstOrDefault(p => p.SteamId == id)?.Team ?? Team.None;
		foreach (var k in replay.Kills)
		{
			var text = k.Attacker is { } a && a != k.Victim
				? $"{name(a)} ✕ {name(k.Victim)} · {Display.Weapon(k.Weapon)}{(k.Headshot ? " · HS" : "")}"
				: $"{name(k.Victim)} died · {Display.Weapon(k.Weapon)}";
			items.Add((k.Tick, text, RoundMapDrawable.TeamColor(TeamOf(k.Attacker ?? k.Victim))));
		}

		foreach (var u in replay.Utility.Where(u => u.Kind is GrenadeKind.Smoke or GrenadeKind.Fire))
		{
			var what = u.Kind == GrenadeKind.Smoke ? "smoke" : TeamOf(u.Thrower) == Team.CounterTerrorist ? "incendiary" : "molotov";
			items.Add((u.StartTick, u.Thrower is null ? $"A {what}" : $"{name(u.Thrower)}'s {what}", RoundMapDrawable.TeamColor(TeamOf(u.Thrower))));
		}

		foreach (var b in replay.Bomb)
		{
			var text = b.Action switch
			{
				BombAction.Planted => $"{name(b.Player)} planted on {b.Site}",
				BombAction.Defused => $"{name(b.Player)} defused the bomb",
				BombAction.Exploded => "The bomb exploded",
				_ => null,
			};
			if (text is not null)
				items.Add((b.Tick, text, b.Action == BombAction.Defused ? Display.CtColor : Display.TColor));
		}

		foreach (var (tick, text, color) in items.OrderBy(i => i.Tick))
			Feed.Add(new ReplayFeedItem(tick, Display.Clock(Math.Max(0, replay.Seconds(tick - replay.FreezeEndTick))), text, color, SeekTo));
	}

	private void SeekTo(ReplayFeedItem item)
	{
		if (_replay is not { } replay)
			return;

		Stop();
		Position = replay.Seconds(item.Tick - replay.StartTick) - SeekLeadSeconds;
	}

	private void UpdateFrame()
	{
		if (_replay is not { } replay)
			return;

		var tick = replay.StartTick + Position * replay.TickRate;
		Map.Tick = tick;
		var sample = (int)replay.SampleOf(tick);

		foreach (var row in CtRoster.Concat(TRoster))
		{
			if (replay.Players.FirstOrDefault(p => p.SteamId == row.SteamId) is not { } p)
				continue;

			var killed = replay.Kills.Any(k => k.Victim == p.SteamId && k.Tick <= tick);
			var alive = p.Has(sample, ReplayFlags.Alive) && !killed;
			var kills = replay.Kills.Count(k => k.Attacker == p.SteamId && k.Tick <= tick && k.Victim != p.SteamId
				&& replay.Players.FirstOrDefault(v => v.SteamId == k.Victim)?.Team != p.Team);
			row.Update(alive ? p.Health[sample] : 0, TraceScene.WeaponAt(p.Weapons, (int)tick), alive, alive && p.Has(sample, ReplayFlags.HasBomb), kills);
		}

		CtTitle = $"CT · {CtRoster.Count(r => r.IsAlive)} alive";
		TTitle = $"T · {TRoster.Count(r => r.IsAlive)} alive";
		foreach (var item in Feed)
			item.IsPast = item.Tick <= tick;

		var sinceFreezeEnd = replay.Seconds(tick - replay.FreezeEndTick);
		ClockText = sinceFreezeEnd < 0 ? $"−{Display.Clock(-sinceFreezeEnd)}" : Display.Clock(sinceFreezeEnd);
		var bomb = BombState.At(replay, tick);
		PhaseText = bomb.Kind switch
		{
			BombStateKind.Exploded => "Bomb exploded",
			BombStateKind.Defused => "Bomb defused",
			_ when tick > replay.EndTick => "Round over",
			BombStateKind.Planted when bomb.Defuser is { } d =>
				$"Planted on {bomb.Site} · {bomb.SecondsLeft:0} s left · {Map.Names.GetValueOrDefault(d, "")} defusing{(bomb.DefuserHasKit ? " with a kit" : "")}",
			BombStateKind.Planted => $"Planted on {bomb.Site} · {bomb.SecondsLeft:0} s left",
			_ when sinceFreezeEnd < 0 => "Freeze time",
			BombStateKind.Dropped => "Bomb dropped",
			_ => "",
		};

		Redraw?.Invoke(this, EventArgs.Empty);
	}

	private void TogglePlay()
	{
		if (IsPlaying)
		{
			Stop();
			return;
		}

		if (_replay is null)
			return;

		if (Position >= MaxPosition)
			Position = 0;

		_playback.Start();
	}

	private bool Advance(double elapsed)
	{
		var next = Position + elapsed * _speed;
		Position = Math.Min(next, MaxPosition);
		return next < MaxPosition;
	}

	private void Step(int seconds)
	{
		Stop();
		Position = Math.Round(Position) + seconds;
	}

	private void SelectSpeed(SpeedOption option)
	{
		foreach (var s in Speeds)
			s.IsSelected = s == option;
		_speed = option.Value;
	}
}
