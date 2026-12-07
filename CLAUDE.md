# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project status

The projects, the Velopack startup hook, update source, database location and migrations are in place. The analysis pipeline works end to end on real demos:
- per-tick parsing
- encounter segmentation
- aim metrics
- features
- outcome labels
- ML training via `tools/Gloria.Trainer`

A base model is shipped in `src/Gloria/models/base/`. A first UI slice runs on real data: Import (drop zone, demo folders, queue), Player (profiles, with search), Overview, Matches, Match, Encounter (with replay), Progress, Compare (against a bundled pro or a tracked friend) and Spray (spray control per full-auto gun). Findings and the gaps against the design are in `docs/ui-spike.md`. The Encounter replay shows where each bullet went (crosshair plus recoil), both players' health, the last hit's damage, weapon icons, the opponent's agent model (pre-rendered sprites) and a radar map of where the duel happened, with the round's utility, bomb and other players as on the Match page. User corrections work and retrain the user's model in the background. Progress has rolling medians, time to kill per gun, a by-weapon table and lost-duel causes, and can add other tracked profiles (not pros) under its title: each gets a colored line, right-aligned so everyone's latest demo is at the right edge, and every chart names the current leader and the most improved (`Data/Queries/ProgressRace`); Overview, Progress and Spray have period selectors and Matches has filters. The Match page's round strip has a bar per round with the damage dealt, on one scale for the match, and a dashed ADR line. Above it, the selected round replays on the radar: all ten players with view cones and trails, kills, smokes, fires, flashes, HEs and the bomb, beside both teams' health, weapons and kills and a clickable list of the round's events. Spray shows, per bullet of the chosen gun's magazine, the share of sprays that reached it and its hit rate, with a marker on the bullet that killed most often, and adds tracked profiles the same way. The Encounter page and the Match page's replay have a "Watch in CS2" button that opens the demo in the game at that moment, following the player. Progress also has a By situation table (range; peeking or holding) and a table of where each gun's bullets land. Beside it, "Replay scenario" starts a practice round in CS2 with the player and the living opponents (as bots that stand still) where they stood at that moment. "Record clip" beside them renders the duel (or 10 s of the round from the replay's position) from the demo to an MP4 in `Videos\Gloria`, first person, through HLAE and FFmpeg; a modal first asks what is on screen (only the crosshair and kill feed, nothing, or the spectator HUD with or without x-ray). Duels fought blinded by a flashbang are marked Flashed and left out of reaction times and habit shares. Progress and Compare also have "Tracking on target": how much of the time the aim stayed on an opponent who moved while being shot at. Demos that land in a saved folder are imported while the app runs.

## Commands

Run from the repo root. `global.json` pins the SDK and opts `dotnet test` into Microsoft.Testing.Platform (xUnit v3), so test filters use xUnit's MTP options, not VSTest's `--filter`.

- Build: `dotnet build Gloria.slnx`
- Test everything: `dotnet test`
- Skip tests that parse the real demos: `dotnet test -- --filter-not-trait "Category=Demo"`. Those tests also skip on their own when `_demos/` has no `.dem` files.
- Run a single test class or method: `dotnet test --project tests/Gloria.Core.Tests --filter-class "Gloria.Core.Tests.Metrics.AimMathTests"`, or `--filter-method "*YawDelta*"`
- Run the app (unpackaged): `dotnet build src/Gloria` and then start `src/Gloria/bin/Debug/net10.0-windows10.0.19041.0/win-x64/Gloria.exe`, or press F5 in Visual Studio
- Add a migration: `dotnet tool restore`, then `dotnet ef migrations add <Name> -p src/Gloria.Data -s src/Gloria.Data -o Migrations`. `DesignTimeDbContextFactory` lets `dotnet ef` run without the MAUI app.
- Train on `_demos/`: `dotnet run --project tools/Gloria.Trainer -c Release -- all` (extract, train, report into `artifacts/training/`), then `-- publish` to copy the bundle into `src/Gloria/models/base/` and commit it. Re-run after changing the analysis; bump the stage's `Version` so cached features are re-extracted.
- Time an import: `dotnet run --project tools/Gloria.Trainer -c Release -- bench` parses the first demo in `_demos/` and times each stage. Measured: parsing (the library) about 4.4 s, our analysis, replays and traces about 0.35 s together. Measure before optimizing the analysis.
- Try console commands on a running CS2: `dotnet run --project tools/Gloria.Trainer -c Release -- console "map de_mirage" 20 status` sends each command over the VConsole socket and prints the answers; a number waits that many seconds. `-- pawns <file.dem>` prints every player and bot at the end of a demo (position, angles, health, weapons), which is how a placement command is checked.
- Reference players (the pros on the Compare page): `dotnet run --project tools/Gloria.Trainer -c Release -- reference --demos _demos/donk --player donk666` (a SteamID64 or a name; `--name` and `--description` set what the app shows). It imports the demos into a database in memory and writes that player's encounters, without traces, to `src/Gloria/Resources/Raw/references/<name>.json` plus `index.json`. Commit them. Re-run after changing the analysis; the app still shows an older one, with a note. Keep pro demos in a subfolder of `_demos/`, so `extract` doesn't train on them.
- Game art: `./build/fetch-assets.ps1` downloads weapon icons (recolored for the dark theme) into `src/Gloria/Resources/Images/Weapons/` and radars plus `maps.json` into `src/Gloria/Resources/Raw/maps/`. Commit the results. The art is Valve's and is bundled by choice.
- App icon: `./build/make-icon.ps1` crops the black margin off `_assets/icon/gloria_icon.png` (git-ignored) into `src/Gloria/Resources/AppIcon/appicon.png` (the `MauiIcon`, which MAUI uses for the window) and `gloria.ico` beside it (the exe's `ApplicationIcon`, and Setup.exe via `pack.ps1`), plus `Resources/Images/logo.png` for the sidebar and welcome page. Commit the results.
- Agent sprites: rendered and committed in `src/Gloria/Resources/Raw/agents/`. To re-render, put the two Sketchfab models in `_assets/models/ct.glb` and `t.glb` (git-ignored; Sketchfab needs a login or an API token, see `tools/Gloria.Sprites/README.md`), then `dotnet run --project tools/Gloria.Sprites`. It renders with three.js in the installed Edge and writes contact sheets to `artifacts/sprites/`. The poses are in `tools/Gloria.Sprites/agents.json`: the CT uses its `tools_preview` clip, the T copies the CT's whole stance, standing and crouched (`matchFrom` with `"team": "ct"`, by limb direction, since the rigs' bone axes differ), and the CT's crouch bends its legs. The tool prints the bone names.
- README GIFs: `./build/make-gifs.ps1` (`-EncounterId N` picks the replayed duel, `-Scenes` a subset). It needs `ffmpeg` on PATH. Each scene starts the app with `GLORIA_RECORD` and `GLORIA_RECORD_SCENE` (`Services/DevRecorder.cs`), which steps the screen frame by frame, saves PNGs into `artifacts/gifs/<scene>/` and quits; ffmpeg writes `docs/media/<scene>.gif`. It uses your real database and current profile, so the names in it show. Commit the GIFs. DevRecorder also has a `round` scene (not in the script yet): with `GLORIA_START_ROUTE=match?demo=N` it records 40 s of a round replay at 4×; `GLORIA_RECORD_ROUND` picks the round and `GLORIA_RECORD_FROM` starts that many seconds after freeze end. It is also the quickest way to see the replay mid-round from a script.
- Package: `./build/pack.ps1 -Version 0.1.0`. This publishes to `artifacts/publish/` and runs `vpk pack` into `releases/`, producing `Gloria-win-Setup.exe`. Keep the `Velopack` NuGet version equal to the `vpk` version in `.config/dotnet-tools.json`.
- Release: push a `v<semver>` tag (`git tag v0.2.0 && git push origin v0.2.0`). `.github/workflows/release.yml` tests, downloads the previous release (for deltas), runs `build/pack.ps1` and publishes with `vpk upload github`. A tag with a `-suffix` becomes a pre-release, which installed copies ignore.
- Test in-app updates without GitHub: install with Setup.exe, then pack a higher version and point `GLORIA_UPDATE_DIR` at `releases/` (as a user environment variable, e.g. `setx`, so the Start menu shortcut sees it). The installed app checks at startup and offers a restart in the sidebar (`Updates/UpdateNotifier`). Setup and uninstall clear `%LocalAppData%\Gloria`, so back up anything there first.
- To click through the UI from a script, use Windows UI Automation (`System.Windows.Automation` in `powershell.exe`). Buttons and pickers are found by their `SemanticProperties.Description`.
- Run the app against a scratch database: set `GLORIA_DATA_DIR`. Settings (saved folders, current profile) live in the database, so a scratch folder starts clean. `GLORIA_IMPORT` (files or folders, `;`-separated) imports demos before anything else. To check a screen from a script, also set `GLORIA_START_ROUTE` (e.g. `encounter?id=12`) and `GLORIA_CAPTURE` (a .png path); `GLORIA_CAPTURE_SCROLL` scrolls down first. `GLORIA_IMPORT` re-analyzes a named file that is stored under an older version; a folder only adds new files. `GLORIA_THROW` throws on the UI thread, to check that the app reports an error and carries on. `GLORIA_CLIP_OPTIONS=1` opens Record clip's options over the start screen, and a capture then shows the modal. Routes of the sidebar pages need `//` (`//trends`); a wrong route fails without a capture. See `Services/DevHooks.cs`. Desktop screenshot tools capture WinUI content as black, so use this instead.
- CI: `.github/workflows/ci.yml` builds everything and runs the non-demo tests on every push to main. Core, Data and Ml treat warnings as errors.

## Solution layout (actual)

- `src/Gloria.Core`: domain layers as namespaces. It has no MAUI reference.
  - `Ingestion`: `IDemoParser`, `DemoFileDemoParser`, the columnar `PlayerTimeline`, `DemoHasher`.
  - `Visibility`: spotted state, with a view-cone fallback.
  - `Encounters`: `EncounterSegmenter`, `ShotAttribution`, `DemoIndex`, `Blindness` (how long a flashbang kept a player blind).
  - `Metrics`: `AimMetricsCalculator`, `AimMath`, `BodyModel`, and `AimThresholds`, the one definition of the cuts the metrics and the rule labels share.
  - `Weapons`: speeds and classes for every gun; `SprayWeapons` holds the magazine sizes of the full-auto guns, the only ones with sprays.
  - `Classification`: the feature extractor and `OutcomeLabeler`.
  - `Analysis`: `DemoAnalyzer`, which runs the whole chain. `HitGroupAnalyzer` counts every player's shots and hits per gun and body part.
  - Versions: `DemoAnalyzer.VersionKey` (`s`, `m`, `f`, `l`) covers what the encounters and features depend on, and the trainer's cache. `DemoImporter.StoredVersionKey` adds what only stored demos depend on: `-k` scoreboard, `-g` round replays, `-r` sprays, `-t` traces, `-h` hit groups. `AnalysisFingerprintTests` fails when the output of the synthetic scenarios changes without a version changing: bump the version of what you changed, then record the new versions and fingerprint in that test.
  - `Aggregation`: `Rolling.Median` for per-demo trends.
  - `Replays`: `RoundReplayBuilder` cuts a `RoundReplay` per round out of the parsed demo: every player's position, yaw, health, flags (alive, ducking, carrying the bomb) and held weapon every 4 ticks, plus kills, utility (`ReplayUtility`, a grenade's start paired with its end by entity) and bomb events. `BombState.At` says where the bomb is at a tick. Bump `RoundReplay.Version` when its content changes.
  - `Sprays`: `SprayAnalyzer` cuts every player's full-auto shots into sprays and counts, per bullet position, the sprays that got there and the hits and kills (`SprayBulletStats`).
  - `Game`: talking to a running CS2. `VConsole` is the console socket's packet format and `VConsoleClient` the connection (commands out, console lines in); `DemoWatch` has the commands for watching a demo from a tick and the log and `status` lines the launcher waits for. `Scenario` is a moment of a round to play again (the viewed player and the living opponents, from a `RoundReplay`), and `ScenarioCommands` the console commands that set it up on a practice server. `ClipCommands` has HLAE's command line and the commands that record a clip (see Recording a clip below).
- `src/Gloria.Data`: EF Core SQLite: `GloriaDbContext`, `Migrations/`, `DatabaseLocation` (`%LocalAppData%\Gloria.Data\gloria.db`, or `GLORIA_DATA_DIR`), and `DatabaseInitializer.Migrate`, which runs at startup.
  - `Import`: `DemoImporter` analyzes a demo once, for every player in it, and stores rounds, encounters, classifications and a compact per-tick trace (`TraceCodec`, format 3: aim angles, plus a `TraceScene` with positions, yaw, health, crouch, held weapons, damage between the two and the deciding death). No parse cache: the pages work without the `.dem`, but re-analysis and Watch in CS2 need it.
  - Re-analysis: a demo stored under another version key is analyzed again when its file is imported again (Overview's re-analyze button queues `OutdatedPathsAsync` with `again: true`). The old rows are replaced in the same transaction as the new ones arrive, so a failed or interrupted import keeps the old results.
  - `DatabaseInitializer.Migrate` copies the database to `gloria.db.bak` before applying migrations to an existing one, and refuses a database with migrations this build doesn't know (a newer Gloria). EF's SQLite provider already uses WAL; the pragma is there as a guarantee.
  - `HitGroupRecord`: per demo, player and gun, the shots and the hits by head, body and limbs. `SettlingFiles` decides when a file in a watched folder has stopped growing.
  - `Queries/Situations`: sorts encounters by range and by who was moving at first contact, with an `EncounterStats` each.
  - Round replays: `RoundReplayCodec` (deltas per player, then Brotli) into the `RoundReplays` table, one row per round, apart from `Rounds` so round queries stay light. About 470 kB per demo, against about 1.1 MB of encounter traces. `GloriaReadModel.RoundReplayAsync` loads one round. `DemoImporter.AnalysisVersionKey` ends in `-g{RoundReplay.Version}`, after `-k`, so bumping it re-analyzes stored demos without touching the trainer's cache. Demos imported before replays have none until they are re-analyzed, which needs their file.
  - `Queries`: `GloriaReadModel`, the UI's read side. Every query takes the viewed profile's SteamID. `Comparison` ranks the metrics of two players (`ComparisonSide`); duels won and reaction times depend on the opposition and aren't ranked.
  - `References`: `ReferencePlayer`, the bundled reference file format (encounter metrics, no traces).
  - `AppSettings`: key-value settings in the `Settings` table. Don't use MAUI `Preferences` or `FileSystem.AppDataDirectory`: unpackaged, they live in `%LocalAppData%\Gloria\Gloria`, inside the Velopack install folder, which `Setup.exe` and uninstall delete.
  - `DemoDates`: user-set played-at dates, kept by content hash so re-analysis doesn't lose them.
  - `SprayBulletRecord`: per demo, player, gun and bullet position, the sprays that reached it, hits and kills. `GloriaReadModel.SprayAsync` sums them into a `GunSpray` per gun (reach, hit rate per bullet, kill bullet, median length).
  - `Corrections`: `CorrectionStore` stores the user's verdicts, keyed so they survive re-analysis. It also applies them to `EncounterRecord.Flags`, builds the training set, and reclassifies stored encounters.
  - Profiles: one SteamID each (`ProfileRecord`). Demos are shared between profiles; switching profile only changes the SteamID filter.
- `src/Gloria.Core/Classification`: aim categories (`AimCategory`), `EncounterFeatures`, `RuleBasedAimLabeler`, and `IAimClassifier` with its rule-based fallback. It has no ML.NET reference.
- `src/Gloria.Ml`: ML.NET. See `docs/ml-classification.md`.
  - `AimModelTrainer` trains one FastTree binary model per category.
  - `AimModelStore` saves and loads bundle folders.
  - `MlAimClassifier` predicts in batches.
  - `AimClassifierFactory` picks the user model, then the base model, then the rules. `SwitchableAimClassifier` lets a retrained model replace it while the app runs. `UserModelFolder` keeps user models in versioned folders behind a `current` file.
  - `OutcomeModelTrainer` and `MlOutcomePredictor` handle FirstShotHit and WonDuel, labeled from the demos.
  - `CrossValidation` evaluates leave-one-demo-out.
  - `FeatureBinReport` produces the trainer report's statistics.
- `tools/Gloria.Trainer`: the dev-time console tool that turns `_demos/` into the base model and `artifacts/training/report.md`.
- `tools/Gloria.Sprites`: the dev-time tool that renders agent models into the replay's sprites (Playwright on the installed Edge).
- `src/Gloria`: the MAUI app (exe `Gloria.exe`, Velopack packId `Gloria`). `Platforms/Windows/Program.cs` holds the custom `Main` with the Velopack hook. `Updates/UpdateSourceFactory` is the single switch point for the update source.
  - Native XAML, dark theme in `Resources/Styles/Theme.xaml`. `AppShell` has a custom sidebar; detail routes (`match`, `encounter`) are created through DI by `ServiceRouteFactory`.
  - `Pages/` and `ViewModels/` (plain `ObservableObject`, no MVVM package). `Graphics/` holds the `GraphicsView` drawables: sparklines, trace charts, the replay and the maps (using `Core/Maps/MapProjection`). `RoundScenePainter` draws a round at a tick (utility, bomb, trails, deaths, players, kill lines) and is shared by the Match page's `RoundMapDrawable` and the Encounter page's `MapDrawable`, which draws the other players faintly behind its two duelists. Anything new about the round goes into `RoundScenePainter`, so both maps show it; each drawable only adds what is its own view's.
  - `Services/`: `ImportQueue` (background import), `ProfileState` (current profile), `DemoSources` (pickers, drag and drop, CS2 replays folder), `DuelOutcomes` (the outcome model on a stored encounter), `UserModelTraining` (background retraining and promotion), `Display` (wording, colors, weapon names and icons, and the number culture), `GameArt` (loads radars and agent sprites from `Resources/Raw` once, outside `Draw`), `ClickableHover` (hand cursor and hover highlight on buttons, pickers and anything with a `TapGestureRecognizer`, applied to every view's handler, so new clickable elements need nothing extra).
  - Unhandled exceptions are handled, written to `crash.log` in the data folder and shown in the sidebar (`Services/AppErrors`), so a failing page query doesn't close the app; no need to wrap every `async void`. Failed imports go to `import-errors.log`, warnings and errors from `ILogger` to `gloria.log` (`Services/FileLog`).
  - The page view models are singletons. They refresh when their page appears, and on imports and profile changes only while it shows (`ViewModels/VisibleRefresh`): subscribe with `Page.Request`, not `RefreshAsync`.
  - `Services/DemoFolderWatcher` imports demos that land in the saved folders while the app runs (setting `auto-import`, on unless `off`; a switch on the Import page).
  - The import queue can be cancelled (`ImportQueue.Cancel`); the analysis takes a `CancellationToken`.
  - A retrained user model is promoted only if it agrees with held-out corrections at least as well as the current one (`Gloria.Ml/HeldOutAgreement`).
  - Progress page: added players are saved in the `progress-players` setting (`ViewModels/ComparedPlayers`, shared with Spray). Its metric list is `Comparison.Metrics`, shared with Compare.
  - Compare page: the current profile against a bundled pro (`Services/ReferencePlayers`, classified with the app's current aim model so both sides are judged alike) or another tracked profile.
  - Match page: `RoundReplayViewModel` (owned by `MatchViewModel`) loads the selected round's replay and drives `Graphics/RoundMapDrawable`. The map zooms to where the round's players went (`ViewOf`), not the whole radar; two-level maps start on the viewed player's level and have a toggle. `ViewModels/PlaybackClock` is the play timer, shared with the Encounter page. `Graphics/MapPainter` has the primitives (dots, cones, crosses, paths) and `Graphics/RoundScenePainter` the round's layer, for both maps.
  - Watch in CS2: a button on the Encounter page and on the Match page's replay (`ViewModels/WatchInGame`) opens the demo in CS2, paused 2 s before the replay's position, first person on the analyzed (or viewed) player. `Services/Cs2Launcher` starts CS2 through `steam://rungameid/730` if it isn't running, then drives it over the VConsole socket; `Services/SteamLibraries` finds the install. It needs the demo file where it was imported from.
  - Replay scenario: the button beside Watch in CS2 on both pages (`ViewModels/ScenarioInGame`, `Cs2Launcher.PlayScenarioAsync`) starts a practice round in CS2 on the demo's map, with the player where they stood at the replay's position and bots where the living opponents stood, each with its gun and health. The bots stand still, facing as the opponents did. The smokes that were up are thrown again, by the player, where they went off. It needs the round's replay, not the demo file. Pressing it again on the same map skips the map load and places everyone anew.
  - Record clip: the third button (`ViewModels/RecordClipInGame`, `Cs2Launcher.RecordClipAsync`). Pressing it first opens the clip options (`Services/ClipOptionsDialog`, a modal `Pages/ClipOptionsPage` with `ViewModels/ClipOptionsViewModel`): radio options for the clip's look (Minimal, Clean, Spectator HUD, Spectator HUD with x-ray; see Recording a clip below), Cancel and Accept. The last look accepted is kept in the `clip-look` setting. The clip is first person on the player. The Encounter page records the duel from 2 s before first contact to 1.5 s after its end, the Match page 10 s from 2 s before the replay's position. It needs CS2 started by HLAE: a CS2 running without it is quit (after asking), and Watch in CS2 and Replay scenario then use the HLAE one as well. `Services/RecordingTools` downloads HLAE (latest release, checked once a day; one folder per version behind a `current` file) and FFmpeg (BtbN's GPL shared build, unless one on PATH has libx264) into `<data folder>\tools\` after asking. The clip goes to `Videos\Gloria`; HLAE's own output goes to a temp folder that is deleted.
  - Spray page: `SprayViewModel` with `Graphics/SprayChartDrawable` (solid line: reach; dashed: hit rate per bullet, hidden below `GunSpray.MinBulletsForHitRate` bullets; ▼: kill bullet). Settings: `spray-players`, `spray-period`, `spray-weapon`.
  - MAUI pitfalls hit so far: see `docs/ui-spike.md`. The main one: use `Grid` columns, not `FlexLayout` with a percentage basis, for cards with long text.
- `tests/Gloria.Core.Tests`, `tests/Gloria.Data.Tests`, `tests/Gloria.Ml.Tests`: xUnit v3. ML tests train on seeded synthetic features (`SyntheticEncounters`). Data tests use in-memory SQLite. `Fixtures/DemoFiles` finds `_demos/` and skips tests when it is empty.
- Package versions are managed centrally in `Directory.Packages.props`.

## Tech stack (decided)

- **.NET with a MAUI UI, Windows only.** This machine has the .NET 10 SDK and the `maui-windows` workload. Target only the Windows TFM (`net10.0-windows10.0.xxxxx`). Drop the Android/iOS/MacCatalyst targets from the MAUI template so builds don't need those toolchains.
- **Installer and updates: Velopack**, not MSIX, MSI or the Store. MSIX was rejected because it can't be installed without a trusted code-signing certificate.
  - **Build settings:** the app is built **unpackaged** (`<WindowsPackageType>None</WindowsPackageType>`) and self-contained (`<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>` plus a self-contained `dotnet publish`).
  - **Packaging:** `vpk pack` (the Velopack CLI, a .NET global tool) turns the publish output into a `Setup.exe`, which installs per-user to `%LocalAppData%\<packId>\` with no admin rights needed. Always pack `dotnet publish` output, never `bin/`.
  - **Signing:** builds are unsigned for now. SmartScreen warns once, when a user runs `Setup.exe`; self-downloaded updates don't trigger it. A signing certificate can be added to `vpk pack` later.
  - **Startup hook:** `VelopackApp.Build().Run()` must be the first thing that runs. MAUI on Windows generates its own `Main`, so define `DISABLE_XAML_GENERATED_MAIN` in the Windows project and write a custom `Program.Main` that calls Velopack before starting the WinUI app.
  - **Update source:** GitHub Releases on `xonium/Gloria` through Velopack's `GithubSource` (stable releases only), published by `.github/workflows/release.yml` with `vpk upload github`. The repo must stay public, since no token is shipped in the app; a separate public releases-only repo would also work. `GLORIA_UPDATE_DIR` swaps in a local release folder for testing. `Updates/UpdateSourceFactory` is the one place to change either.
- **Embedded database: SQLite**, through `Microsoft.Data.Sqlite` or EF Core's SQLite provider. The SQLite native library ships with the NuGet package, so the app needs no separate database install.
  - **Location:** create the file at first run in a per-user folder **outside the Velopack install directory**, e.g. `%LocalAppData%\Gloria.Data\`. Velopack replaces the app folder on every update, so a database stored there would be lost.
  - **Migrations:** schema changes go through migrations that run at startup, because installed copies keep their old database across updates.
- **Aim classification: ML.NET** (`Microsoft.ML` + `Microsoft.ML.FastTree`), one binary model per category.
  - Labels come from `RuleBasedAimLabeler` first. User corrections override them, with a higher example weight.
  - A base model ships with the app, and the user's retrained model lives in `%LocalAppData%\Gloria.Data\models\user\`.
  - ML.NET is not trim-safe, so don't enable trimming.
  - Bump `EncounterFeatures.SchemaVersion` whenever the features change; saved models with another version are refused.
  - Design and next steps: `docs/ml-classification.md`.
- **Demo parsing in .NET:** prefer a managed CS2 parser such as `DemoFile.Net` (`DemoFile.Game.Cs` package). That keeps the MSI free of native interop. Choosing `demoparser2` instead would mean shipping its native library and wrapping it.

## Solution layout (intended)

Each layer from the domain model below gets its own project, so analysis code can be tested without MAUI:

- A core class library holding ingestion, encounter segmentation, aim metrics and aggregation. It must not reference MAUI.
- A data project holding the SQLite schema and repositories. It stores demo metadata (file hash, map, date, players), parsed per-tick data or a cache of it, encounters, and computed metrics. Key demos by content hash, so re-importing a demo is detected and analysis can be re-run when the metric code changes.
- The MAUI app. It only calls the core and data projects, and it hosts the Velopack startup hook and update check.
- Test projects for the core library. Tests must not depend on the 200 MB+ demos in `_demos/`. Use small extracted fixtures, or skip tests when the demos are missing.

Parsing a demo takes seconds or more. Run imports off the UI thread, show progress, and support importing many demos at once.

## What the application does

Gloria analyzes Counter-Strike 2 demo files to show one player how they aim and how to improve. The user loads one or more demos and picks a player (by SteamID). The app breaks each match into rounds, and each round into **combat encounters** (engagements). It scores every encounter, then aggregates across many demos so the player can see whether they are getting better or worse over time.

The questions each encounter must answer:

1. **Overshoot / undershoot.** As the crosshair moves toward an enemy, does it go past the target and come back (overshoot), or stop short and need small corrections (undershoot)?
2. **Stopping before shooting (counter-strafing).** Was the player's velocity low enough for accurate fire when they shot? Moving shots are inaccurate in CS2.
3. **Haste.** After the enemy became visible, did the player fire too early, before their crosshair was on target and/or before they had stopped? Or was their reaction slow?

The UI shows rounds and their encounters, so the user can drill down from trends across demos, to a match, to a round, to a single encounter.

## Domain model (intended layering)

Keep these layers separate. Parsing is slow, and analysis heuristics will change often:

- **Demo ingestion**: parse `.dem` into normalized per-tick player state (position, velocity, view angles yaw/pitch, active weapon, alive/team) and events (`weapon_fire`, `player_hurt`, `player_death`, round start/end, spotted/visibility). Cache the parsed output so the analysis can be re-run without re-parsing the demo.
- **Encounter segmentation**: turn the tick stream into encounters between the analyzed player and an opponent. An encounter runs from first visibility/contact to a kill, death, disengage, or timeout.
- **Aim metrics** (per encounter): the angular error between the view direction and the direction to the enemy over time, overshoot/undershoot classification, velocity at each shot, time from first visibility to first shot, and time from first visibility to crosshair-on-target.
- **Aggregation**: per-round, per-match and cross-demo trends for the selected player.
- **UI**: consumes the aggregated and per-encounter results. It must not parse demos itself.

## Demo data facts

- Files in `_demos/` are CS2 Source 2 demos: the magic header is `PBDEMS2`, protobuf-based, roughly 200–270 MB each. Never read them into context or open them with text tools. Process them only through a demo parser.
- Use an existing CS2-capable parser rather than writing one. Examples are `demoparser2` (Rust core, with Python/JS bindings) and `demoinfocs-golang` v4+.
- Demos store state at a fixed tick rate, but CS2 uses sub-tick input, so a shot can fall between recorded ticks. Account for this when you line up shots with view angles and velocity.
- Recorded view angles do not equal the bullet direction: recoil and aim punch offset shots. Keep "where the crosshair was" separate from "where the shot went".
- The speed at which a player counts as "stopped" depends on the weapon (it is a fraction of that weapon's max movement speed). Take these thresholds from weapon data; don't hardcode one global value.
- The game's "spotted" state is not true line of sight. Treat visibility-based timings (reaction time, haste) as approximations, and keep the visibility source swappable.
- Keep `_demos/` out of version control. The files are too large.
- Measured on these demos with DemoFile.Net 0.45:
  - **Spotted state:**
    - Read `pawn.EntitySpottedState.SpottedByMask` on the target. Observer bit = `controller.EntityIndex - 1`.
    - It updates only about every 33 ticks, so visibility onsets are uncertain by up to ~0.5 s.
  - **Event timing:**
    - `player_hurt` lands on the same tick as its `weapon_fire`.
    - The view angles at the tick *before* the fire tick match where the shot went best.
  - **Weapon names:**
    - Fire events and item names carry the `weapon_` prefix; hurt and death events don't.
    - Normalize with `StaticWeaponData.Normalize`.
    - `player_hurt` names the base item, not the variant: an M4A1-S hit says `m4a1` and a USP-S hit `hkp2000`, while `weapon_fire` and `player_death` say `m4a1_silencer` / `usp_silencer`. Match fires to hurts with `StaticWeaponData.SameGun`. Before segmenter version 3 every M4A1-S and USP-S hit counted as a miss.
    - The pawn's active item name (`ActiveWeapon`) does name the variant, so `TraceDamage` takes the attacker's held weapon when it is the same gun.
  - **Damage:** `dmg_health` is not exact: an 18-damage hit can kill at 19 HP. Use the per-tick `Health` for health, and `dmg_health` only as the hit's reported damage.
  - **Time to kill:** seconds from the player's first shot at the opponent (hit or miss) to the kill (`Encounters/TimeToKill`).
    - On a `Kill` the segmenter ends the encounter on the kill tick, so it is `(EndTick − FirstShotTick) / TickRate`. Stored as `EncounterRecord.TimeToKill` on every kill; the `TimeToKill` migration filled it in for demos already imported.
    - Only kills on opponents at full health at the start count (`TimeToKill.Counts`), so chip damage from teammates doesn't flatter it. Armor isn't known, and a duel finished with a grenade or knife still counts.
    - Per gun, kills are grouped by the first-shot weapon. They are sparse, so the Progress lines pool the kills of the last 5 demos (`Rolling.PooledMedian`).
    - Keep it out of `EncounterFeatures`: it only exists for kills, so it gives away the outcome.
  - **Scoreboard numbers:** `Analysis/PlayerMatchStats` counts kills, deaths and damage for every player at import and stores them on `DemoPlayerRecord` (null for demos imported before parser version 6). Kills follow the scoreboard (a team kill is −1); damage is the health removed from enemies, from the hurt event's remaining `health` (parser version 6), utility included; ADR divides by the rounds with a known side in `TeamsByRound`. `DamageByRound` splits the damage by round in the same order (null for demos imported before it), and the Match page draws it as bars under the round strip. `PlayerMatchStats.Version` is the `-k` part of `DemoImporter.AnalysisVersionKey`, outside `DemoAnalyzer.VersionKey`, so bumping it re-analyzes stored demos without invalidating the trainer's cached features.
  - **Sprays (parser version 7):**
    - Each `WeaponFireEvent` carries the shooter's `pawn.ShotsFired` (`m_iShotsFired`). It counts up while fire is held and resets on release.
    - The game event can arrive before the pawn's update for that tick, so `DemoFileDemoParser` reads the counter after the command finishes, when it includes the shot. Read that way, it is 1 on every shot after a pause, and 98% of shots fired within 7 ticks of the last one read one more than it (`SprayDemoTests`).
    - `SprayAnalyzer` starts a new spray when the counter doesn't climb, the gun changes, or 0.5 s passes without a shot. The counter keeps climbing when fire is held through a reload. Bullets past the magazine size stay on the last bullet.
    - A bullet that hits two players is one hit: hits are counted per fire event, not per `AttributedShot`. Only shots in live rounds count.
  - **Round replay (grenades and bomb):** the parser reads them for the replay only, so `DemoFileDemoParser.Version` stayed at 7 (the replay has its own version).
    - Smokes, HEs, flashes and decoys come from their detonate and expire events, which name the thrower and the grenade's entity. A smoke lasts a median 22 s.
    - `inferno_startburn` names no thrower, and matching it to the nearest `molotov_detonate` by position found none. The `CInferno` entity's `OwnerEntity` is the thrower's pawn: that found all 66 fires in the first demo.
    - The bomb carrier is read per tick from the pawn's weapons (a `CC4` among `pawn.Weapons`), not from pickup and drop events. `bomb_pickup` fires at every spawn.
    - `bomb_dropped` happens where the dropper stands, so the `Dropped` event's position follows the `CC4` entity's origin until someone picks it up.
    - Bomb events' `site` is an entity index, not A or B. The letter comes from the nearer of `PlayerResource.BombsiteCenterA` and `BombsiteCenterB`.
    - Round end reasons: 1 is target bombed, 7 bomb defused, 8 Ts eliminated, 9 CTs eliminated.
  - **Watching a demo in CS2 (build 14201):**
    - CS2 always listens on its VConsole socket, 127.0.0.1:29000; no launch option is needed. Packets have a 12-byte header (type, version `0x00D4`, 32-bit big-endian total length at offset 6); `CMND` runs a command, and `PRNT` carries a console line from byte 28 of its body. On connect, the game replays its console history between "VConsole Buffered Messages" banners. A client that connects while CS2 is still starting gets that replay many seconds later, or none, so the menu-ready line (`ChangeGameUIState: … -> CSGO_GAME_UI_STATE_MAINMENU`) has to be looked for in the history as well as live.
    - Starting `cs2.exe` directly fails with "Access is denied", and `steam.exe -applaunch 730 …` dropped the extra arguments, so CS2 is started through Steam with none, and everything goes over the socket.
    - `playdemo "<absolute path>"` works, with no copy under `game/csgo`. Loading ends with `Host activate: Playing Demo (<path>)`; about 3 s later CS2 skips to the first playable tick by itself, so jumping before that is undone.
    - `demo_gototick` takes the **demo tick** (what Gloria stores; `demo_info` prints the game-tick offset as `server_start_tick`). Its "pause" argument doesn't pause: send `demo_pause` first, and the demo stays paused through the jump. A jump ends with `Demo Skipping finished at tick N`.
    - `spec_player` takes a name in quotes or the entity index (`controller.EntityIndex`, not index − 1). `spec_mode 1` is first person.
    - `status` says `Client:  Connected [DEMO]` during a demo, and the main menu runs its background map on a loopback server with an `<empty>` spawn group. Anything else is a game that `playdemo` would leave, so the user is asked first. Right after a cold start, `status` can look like a game while the menu's map loads, so the check is skipped when Gloria started CS2 itself.
    - CS Demo Manager does the same with a native server plugin, loaded through an edited `gameinfo.gi`. That is too fragile for us; the socket is enough.
  - **Placing players on a practice server (build 14201, `sv_cheats 1`):** found with the Trainer's `console` and `pawns` commands.
    - `map de_mirage` loads a local server; `Host activate: Loading (de_mirage)` marks the load, and the player spawns a few seconds later. `jointeam 2 1` (T) or `3 1` (CT) picks the side, also from the team menu. `mp_restartgame 1` ends with a `BeginMatch` line.
    - The console has no command that prints another player's position, and spectating doesn't move `getpos`. To check a placement, record with SourceTV (`tv_enable 1` before the map loads, `tv_delay 0`, `tv_record x`, `tv_stoprecord`; the file lands in `game/csgo`) and read it with `pawns`. The client's own `record` wrote no file. With SourceTV on, `status` prints the TV's block and its `#end` first.
    - `setpos_exact` takes the feet (what the demo stores); `getpos` prints the eyes, 64 units up, and `getpos_exact` the feet. A position inside the floor turns noclip on.
    - `ent_fire <pawn index> SetAbsOrigin "x y z"` and `SetHealth n` work on any pawn, the player's too. The position holds under `bot_stop 1`; a bot let go (`bot_stop 0`) jumps back and walks off, and `bot_freeze 1` doesn't hold it. `setpos_player` moved a bot once, given its userid plus one, and did nothing in later tries, so it isn't used.
    - Pawns have the class `player`; `ent_find player` lists their indexes and ends with `Found N matches.`, without saying whose they are. Adding bots one at a time and taking the new index is how a bot's pawn is known. `ent_hierarchy <pawn>` lists its weapons.
    - A bot spawns with its team's `mp_t_default_primary` / `mp_ct_default_primary` (and `_secondary`), so setting it before each `bot_add_t` gives every bot its own gun. With `mp_respawn_on_death_t 1` a bot added mid-round spawns at once. `mp_free_armor 2` gives everyone armor and helmet.
    - `bot_add_t` adds exactly one bot in `bot_quota_mode fill`; in `normal` it also added one to the other team. `bot_kick` after `bot_quota 0` in `normal` kicked SourceTV as well.
    - Nothing turns a bot once it stands. `SetAbsAngles`, `ent_setang` and `bot_place` (which moves bots in turn to the crosshair) leave its yaw; `bot_mimic 1` turns every bot the player's way, but only while it is on. `bot_crouch` is for all bots.
    - A bot spawns facing the way its spawn point does, and spawn points take inputs by class: `ent_fire info_player_terrorist SetAbsAngles "0 33 0"` (or `info_player_counterterrorist`) turns all of a team's. Doing that before each `bot_add_t` gave bots within 2° of the yaw asked for, and it stays after the pawn is moved. The spawn points keep the last yaw until the map reloads.
    - Only a thrown smoke blooms. A `smokegrenade_projectile` made with `ent_create` lies there as a dud for good, and no input sets it off. The player can throw one from the console: `give weapon_smokegrenade`, `slot4`, then 1.5 s later `+attack` and 0.7 s after that `-attack` (`use weapon_smokegrenade` with both sent at once threw nothing). Looking straight down, it lands at the feet, and its projectile is gone about 20 s later, as a real smoke's is. So a scenario's smokes all start fresh, whatever time they had left in the demo.
    - `hurtme n` is damage, which armor reduces; `SetHealth` on the player's own pawn sets it exactly.
    - Bots that fight back (spike, `docs/scenario-bots.md`): a bot placed with `SetAbsOrigin` and let go (`bot_stop 0`) fights from its spot and walks off only after its kill. `bot_freeze 1` holds it but also stops it turning and shooting. A behavior tree (`mp_bot_ai_bt`, a text KV3 file, set before `bot_add`; an absolute path outside the CS2 install works, for the tree's `config` and subtree files too, and a bot keeps its tree after the convar is set back to `""`) without `action_combat_positioning` and the hunting branch holds the spot and shoots; its `config` file sets reaction and aim times. A freshly released bot takes 1.5–2.3 s to its first shot whatever the tree, the difficulty or the config; once engaged it reacts in about 0.5 s.
    - `Gloria.Trainer -- pawns <demo> <N>` prints every pawn every N ticks with each shot, hit and death. Turning the player 1° (`setang_exact`) along with a command marks its moment in a SourceTV recording.
  - **Recording a clip in CS2 (build 14201, HLAE 2.193.2):** the way CS Demo Manager does it, without its server plugin.
    - HLAE starts CS2 itself: `HLAE.exe -noGui -autoStart -noConfig -afxDisableSteamStorage -customLoader -hookDllPath <hlae>\x64\AfxHookSource2.dll -programPath <cs2.exe> -cmdLine "-steam -insecure -novid -sw -w 1920 -h 1080"`. `status` then says `insecure`. The VConsole socket works as usual, so everything else is sent over it.
    - The "Access is denied" from starting `cs2.exe` outside Steam came from another game's kernel anti-cheat, Akros (`aac-driver`): it refuses to create that one process (error 5) while other exes in the folder start. With it shut down, HLAE starts CS2. HLAE shows the failure in a window titled "HLAE Error" and waits there.
    - A stock CS2 answers `mirv_streams` with "Unknown command"; under HLAE it lists the subcommands. That is how a running CS2 is checked.
    - `demo_ui_mode 0` (default 2) hides the playback bar, but only for a demo loaded after it is set; set mid-demo it changes nothing. Set back to 2 with `demoui`, only a thin progress line came back, so Watch in CS2 reloads the demo after a recording left it at 0. `r_show_build_info 0` and `cl_trueview_show_status 0` remove the remaining overlays.
    - What is on screen is the clip's look (`ClipLook`, commands in `ClipCommands.Look`), chosen in the clip options:
      - Minimal: `cl_draw_only_deathnotices 1` leaves only the crosshair and the kill feed.
      - Clean: `cl_drawhud 0` (a cheat convar; the clip sets `sv_cheats 1` first) removes everything, the crosshair and the kill feed too, leaving the game and the gun.
      - Spectator HUD: the demo's own HUD with `spec_show_xray 0`, which removes the outlines and names of players through walls.
      - Spectator HUD with x-ray: the demo's HUD as CS2 shows it, `spec_show_xray 1`.
    - Every look sends `mirv_deathmsg localPlayer x<SteamID64>`, which highlights the followed player's kills in the feed as the game highlights your own, and `cl_spec_show_bindings 0`.
    - A demo has only the spectator's HUD: money and weapons under the top bar's avatars, and a name panel with health and ammo at the bottom. Nothing turns it into a player's. HLAE's `mirv_panorama panelStyle panelId=<id> opacity=0` hides whole Panorama panels (`__mirv_panorama_print_children <id>` lists them), but those parts have no ids of their own.
    - All of these work mid-demo. `ClipCommands.AfterClip` puts them back, x-ray to the user's archived value, so Watch in CS2 has its HUD.
    - `mirv_cmd addAtTick <tick> <command>` takes the **demo tick**. Scheduling `mirv_streams record start` and `record end` there gave exactly the frames between the two ticks (6070 to 6465 at 64 tick: 371 frames at 60 fps). `record start` sent while paused records the paused frames too (2 s of a frozen picture), so the demo is resumed from a tick a second earlier.
    - `mirv_streams settings add ffmpeg gloria "… {QUOTE}{AFX_STREAM_PATH}\\video.mp4{QUOTE}"` with `record screen settings gloria` pipes the frames into FFmpeg, found through `<hlae>\ffmpeg\ffmpeg.ini`. `record name "<folder>"` writes `take0000\video.mp4` and, with `record startMovieWav 1`, `audio.wav` of the same length. Adding the setting again prints `AFXERROR: There is already a setting named gloria` and keeps the old one.
    - The end of a take prints `Finishing movie: … [371 frames @ 60.000000 == 6.183333 seconds]`.
  - **Flashbangs (parser version 9):** `player_blind` names the victim, the thrower and `blind_duration`, which includes the fade at the end. `Blindness.SecondsFrom` is how long the player stayed blind from first contact, by flashes up to their first shot; 0.5 s or more makes the duel Flashed (`EncounterRecord.BlindSeconds`). `GloriaReadModel.Tally` leaves flashed duels out of the reaction-time median, the habit counts, Clean and Pre-aimed (`EncounterStats.Judged` is their denominator); they still count as won or lost. In the first demo about 1 duel in 150 is flashed.
  - **Crosshair height (metrics version 7):** `BodyModel.CrosshairHeight` is how far above or below the opponent's eyes the crosshair's pitch points at their distance, in world units, at the start of the flick (`EncounterRecord.PreAimHeight`). Within 10 units is head level. About a third of flicks start there in the user's demos, 43% in donk's.
  - **Tracking (metrics version 8):** `AimMetricsCalculator.Tracking` looks at the ticks from the first shot at the opponent to the last where the opponent moves across the player's view at 5°/s or more (the player's own strafing included). Only between shots, because there the player is certainly trying to stay on them; the spotted state is too coarse to say so elsewhere.
    - The aim point is the crosshair plus recoil (`Recoil.BulletView`), so a controlled spray counts as on target.
    - `TrackingSeconds` is that time, `TrackingOnTarget` the share of it on the body (the same tolerance as time to on-target), `TrackingLag` the mean horizontal offset along the opponent's motion in degrees (negative trails). All null below 0.25 s of tracking.
    - Measured on 31 demos: 48% of encounters have a value, about 14 per player and demo. The share is 35% by time (48% under 500 units, 20% over 1500), the median lag −0.8°: aim trails. Duels won rise from 49% in the lowest quarter of the share to 74% at 75% and up. donk's share is 29% over 63 encounters, no higher than the others', so it depends on the opponents' movement, and a kill ends the tracking: the metric is marked as depending on the opposition and isn't ranked on Compare.
    - `EncounterStats` sums the seconds over duels not fought flashed, so "Tracking on target" is by time. Keep all three out of `EncounterFeatures`: they come from the shots after the first.
    - The trainer report has a Tracking section (`ReportCommand.Tracking`) to check the thresholds after a change.
  - **Hit groups:** `player_hurt`'s `hitgroup` is 1 head, 2 chest, 3 stomach, 4 to 7 arms and legs, 0 generic (counted as body). `HitGroupAnalyzer` counts per attributed shot, so a bullet through two players or a shotgun blast is one hit.
  - **Headshot kills:** `EncounterRecord.Headshot` is the death event's flag on a kill. Keep it, the blind seconds, the crosshair height and the speeds at contact out of `EncounterFeatures` unless the schema version is bumped and the model retrained.
  - **Maps:** radar pixel = ((x − pos_x) / scale, (pos_y − y) / scale) on the 1024 px radar. Nuke, Vertigo and Train have a lower level, below `lowerBelow` altitude in `maps.json`.
  - **API pitfall:** `parser.GameRules` throws until the game rules entity exists.
  - **First round:**
    - These demos start recording inside the first live round's freeze time, with no `round_start` for it.
    - `round_announce_match_start` lands on that round's freeze-end tick, so it marks the round as live rather than ending a warmup before it.
    - `RoundTracker` handles this; before parser version 5 the first round was dropped.
  - **Aim punch (recoil):**
    - Read `pawn.AimPunchServices.PredictableBaseAngle` and `PredictableBaseAngleVel`. They are networked only when a shot changes them, stamped at `PredictableBaseTick + PredictableBaseTickInterpAmount` in half ticks (divide by 128 for seconds; `CurrentGameTick` divides by 64).
    - Evolve them to the sample time with the game's decay (`Recoil.Evolve`: exponential 8, linear 18°/s, velocity 4.5). `DemoFileDemoParser` stores the evolved punch per tick.
    - **DemoFile.Net 0.45 decodes these `QAngle`s as 32-bit quantized angles**, so they read around 90° or 270°. They hold plain floats: recover them from the bits (`DemoFileDemoParser.FloatField`). `RecoilDemoTests` fails if a parser update changes this.
    - Bullet direction = view angles on the tick before the fire tick + 2 × punch (`Recoil.Scale`, CS2's weapon_recoil_scale). The fit on 1,923 hits in 5 demos gives k = 1.9 overall, and 1.75–2.15 at every position in a burst.
    - With recoil, the median error from the bullet to the victim's body falls from 0.77° to 0.47°, and hits on the body rise from 64% to 79%. For shots 6–9 of a spray the error falls from 3.60° to 0.54°.
    - Not the aim punch: `CameraServices.CsViewPunchAngle` is the camera kick. The scale it would need grows from 0 at the second shot to over 3 in long sprays. `UnpredictableBaseAngle` (probably punch from taking damage) made the fit worse and is ignored.
    - Random spread isn't in the demo, so the bullet direction is crosshair plus recoil only.
