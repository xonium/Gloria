using Gloria.Core.Strategies;
using Gloria.Data.Queries;
using Gloria.Ml.WinProbability;
using Gloria.ViewModels;
using Microsoft.Extensions.Logging;

namespace Gloria.Services;

/// <summary>
/// The Strategies page's win-probability model (docs/strategies.md): loaded from the data folder at startup, and
/// trained again in the background from every stored round once there are <see cref="WinProbabilityTrainer.MinRounds"/>
/// of them and the corpus has grown by <see cref="RetrainGrowth"/> since the last training. Members are meant for the UI
/// thread; training runs on the pool.
/// </summary>
public sealed class WinModelTraining : ObservableObject
{
	/// <summary>How much the corpus must grow before the model trains again.</summary>
	public const double RetrainGrowth = 0.05;

	private readonly GloriaReadModel _readModel;
	private readonly string _folder;
	private readonly ILogger<WinModelTraining> _log;
	private WinProbabilityModel? _model;
	private bool _isTraining;
	private bool _again;
	private bool _loaded;

	public WinModelTraining(GloriaReadModel readModel, ImportQueue queue, string folder, ILogger<WinModelTraining> log)
	{
		_readModel = readModel;
		_folder = folder;
		_log = log;
		queue.DemoImported += (_, _) => MainThread.BeginInvokeOnMainThread(() => _ = CheckAsync());
	}

	/// <summary>The current model, or null while there is none.</summary>
	public IWinProbability? Model
	{
		get
		{
			EnsureLoaded();
			return _model;
		}
	}

	public WinProbabilityManifest? Manifest => Model is null ? null : _model!.Manifest;

	public bool IsTraining
	{
		get => _isTraining;
		private set
		{
			if (Set(ref _isTraining, value))
				OnPropertyChanged(nameof(Status));
		}
	}

	/// <summary>One line on what ranks the strategies, for the page.</summary>
	public string Status => (Manifest, IsTraining) switch
	{
		(_, true) when _model is null => $"Training the win-probability model on every imported round…",
		({ } m, var training) => $"Win-probability model: {m.Rounds} rounds from {m.Demos} demos"
			+ (m.Auc is { } auc ? $", AUC {auc:0.00} on unseen demos" : "")
			+ (training ? " · retraining…" : ""),
		_ => $"No win-probability model yet: it trains once {WinProbabilityTrainer.MinRounds} rounds are imported. Until then strategies are ranked by their smoothed win rate.",
	};

	/// <summary>Raised on the UI thread when a new model replaces the old.</summary>
	public event EventHandler? ModelChanged;

	/// <summary>Trains in the background if the corpus is big enough and has grown; returns at once.</summary>
	public async Task CheckAsync()
	{
		EnsureLoaded();
		if (IsTraining)
		{
			_again = true;
			return;
		}

		try
		{
			var maps = await _readModel.StrategyMapsAsync();
			var rounds = maps.Sum(m => m.Rounds);
			if (rounds < WinProbabilityTrainer.MinRounds)
				return;
			if (_model is { } current && rounds < current.Manifest.Rounds * (1 + RetrainGrowth))
				return;

			IsTraining = true;
			var model = await Task.Run(async () =>
			{
				var corpus = await _readModel.WinCorpusAsync();
				var rows = WinProbabilityTrainer.Rows(corpus.Rounds, m => corpus.Sites.GetValueOrDefault(m, SiteCenters.None));
				var trained = WinProbabilityTrainer.Train(rows, corpus.Rounds.Count);
				trained.Save(_folder);
				return trained;
			});
			_model = model;
			OnPropertyChanged(nameof(Model));
			OnPropertyChanged(nameof(Manifest));
			OnPropertyChanged(nameof(Status));
			ModelChanged?.Invoke(this, EventArgs.Empty);
		}
		catch (Exception ex)
		{
			_log.LogWarning(ex, "Training the win-probability model failed");
		}
		finally
		{
			IsTraining = false;
		}

		if (_again)
		{
			_again = false;
			await CheckAsync();
		}
	}

	private void EnsureLoaded()
	{
		if (_loaded)
			return;
		_loaded = true;
		_model = WinProbabilityModel.Load(_folder);
	}
}
