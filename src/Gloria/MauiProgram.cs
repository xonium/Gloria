using Gloria.Core.Analysis;
using Gloria.Core.Classification;
using Gloria.Core.Ingestion;
using Gloria.Core.Weapons;
using Gloria.Data;
using Gloria.Data.Corrections;
using Gloria.Data.Import;
using Gloria.Data.Queries;
using Gloria.Ml;
using Gloria.Pages;
using Gloria.Services;
using Gloria.Updates;
using Gloria.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Gloria;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		Display.UseCulture();
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});
		ClickableHover.Install();

#if DEBUG
		builder.Logging.AddDebug();
#endif
		builder.Logging.AddProvider(new FileLogProvider());

		var databasePath = DatabaseLocation.EnsureDefaultPath();
		var userModels = Path.Combine(DatabaseLocation.DataDirectory, "models", "user");
		var baseModels = Path.Combine(AppContext.BaseDirectory, "models", "base");
		builder.Services.AddDbContextFactory<GloriaDbContext>(options =>
			options.UseSqlite(DatabaseLocation.ConnectionString(databasePath)));
		builder.Services.AddSingleton<IDemoParser, DemoFileDemoParser>();
		builder.Services.AddSingleton<IWeaponData, StaticWeaponData>();
		// Retrained models live next to the database; the base model ships with the app.
		// One switchable classifier, so a retrained user model replaces it everywhere at once.
		var startedWithUserModel = false;
		builder.Services.AddSingleton(services => new SwitchableAimClassifier(AimClassifierFactory.Create(
			userModels,
			baseModels,
			reason => services.GetRequiredService<ILogger<IAimClassifier>>().LogWarning("Aim model not used: {Reason}", reason),
			directory => startedWithUserModel = directory != baseModels)));
		builder.Services.AddSingleton<IAimClassifier>(services => services.GetRequiredService<SwitchableAimClassifier>());
		builder.Services.AddSingleton<CorrectionStore>();
		builder.Services.AddSingleton(services =>
		{
			// Resolving the classifier first sets startedWithUserModel.
			var classifier = services.GetRequiredService<SwitchableAimClassifier>();
			return new UserModelTraining(
				services.GetRequiredService<CorrectionStore>(),
				classifier,
				services.GetRequiredService<AppSettings>(),
				userModels,
				startedWithUserModel,
				services.GetRequiredService<ILogger<UserModelTraining>>());
		});
		builder.Services.AddSingleton(services => new DuelOutcomes(OutcomePredictorFactory.Create(
			userModels,
			baseModels,
			reason => services.GetRequiredService<ILogger<DuelOutcomes>>().LogWarning("Outcome model not used: {Reason}", reason))));
		builder.Services.AddSingleton<AppSettings>();
		builder.Services.AddSingleton<DemoDates>();
		builder.Services.AddSingleton<DemoAnalyzer>();
		builder.Services.AddSingleton<DemoImporter>();
		builder.Services.AddSingleton(services => new GloriaReadModel(
			services.GetRequiredService<IDbContextFactory<GloriaDbContext>>(),
			services.GetRequiredService<DemoImporter>().AnalysisVersionKey));
		builder.Services.AddSingleton<ImportQueue>();
		// The Strategies page's win-probability model, trained from the stored rounds, lives next to the database.
		builder.Services.AddSingleton(services => new WinModelTraining(
			services.GetRequiredService<GloriaReadModel>(),
			services.GetRequiredService<ImportQueue>(),
			Path.Combine(DatabaseLocation.DataDirectory, "models", "winprob"),
			services.GetRequiredService<ILogger<WinModelTraining>>()));
		builder.Services.AddSingleton<DemoFolderWatcher>();
		builder.Services.AddSingleton<ProfileState>();
		builder.Services.AddSingleton<GameArt>();
		builder.Services.AddSingleton<RecordingTools>();
		builder.Services.AddSingleton<ClipOptionsDialog>();
		builder.Services.AddSingleton<ScenarioOptionsDialog>();
		builder.Services.AddSingleton<Cs2Launcher>();
		builder.Services.AddSingleton<HighlightReel>();
		builder.Services.AddSingleton<ReferencePlayers>();
		builder.Services.AddSingleton<UpdateService>();
		builder.Services.AddSingleton<UpdateNotifier>();

		builder.Services.AddSingleton<ShellViewModel>();
		builder.Services.AddSingleton<AppShell>();
		// Top-level pages and their view models live for the app's lifetime; detail pages are created per visit.
		builder.Services.AddSingleton<PlayerViewModel>();
		builder.Services.AddSingleton<ImportViewModel>();
		builder.Services.AddSingleton<OverviewViewModel>();
		builder.Services.AddSingleton<MatchesViewModel>();
		builder.Services.AddSingleton<TrendsViewModel>();
		builder.Services.AddSingleton<CompareViewModel>();
		builder.Services.AddSingleton<SprayViewModel>();
		builder.Services.AddSingleton<HighlightsViewModel>();
		builder.Services.AddSingleton<OffAnglesViewModel>();
		builder.Services.AddSingleton<StrategiesViewModel>();
		builder.Services.AddTransient<MatchViewModel>();
		builder.Services.AddTransient<EncounterViewModel>();
		builder.Services.AddTransient<WelcomePage>();
		builder.Services.AddTransient<PlayerPage>();
		builder.Services.AddTransient<ImportPage>();
		builder.Services.AddTransient<OverviewPage>();
		builder.Services.AddTransient<MatchesPage>();
		builder.Services.AddTransient<TrendsPage>();
		builder.Services.AddTransient<ComparePage>();
		builder.Services.AddTransient<SprayPage>();
		builder.Services.AddTransient<HighlightsPage>();
		builder.Services.AddTransient<OffAnglesPage>();
		builder.Services.AddTransient<StrategiesPage>();
		builder.Services.AddTransient<MatchPage>();
		builder.Services.AddTransient<EncounterPage>();

		var app = builder.Build();

		try
		{
			DatabaseInitializer.Migrate(app.Services.GetRequiredService<IDbContextFactory<GloriaDbContext>>(), databasePath);
		}
		catch (Exception ex)
		{
			// The shell shows this and quits: running on a database that didn't migrate would only fail later.
			AppErrors.Log(ex);
			AppErrors.StartupError = ex is DatabaseException ? ex.Message : $"Gloria couldn't open its database: {ex.Message}";
		}

		return app;
	}
}
