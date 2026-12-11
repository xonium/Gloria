# Strategies

The Strategies page looks at every imported round on a map, whoever played it. For one side and buy type, it groups the rounds that started out alike into strategies. Each strategy is ranked by how much more it won than the economy predicted. Its winning rounds are turned into one plan that plays back on the radar.

Code: `src/Gloria.Core/Strategies/` (mining), `src/Gloria.Ml/WinProbability/` (the model), `src/Gloria.Data/Queries/StrategyQueries.cs` (query), `src/Gloria/ViewModels/StrategiesViewModel.cs` with `Pages/StrategiesPage.xaml` and `Graphics/StrategyMapDrawable.cs` (UI), and `tools/Gloria.Trainer/WinProbCommand.cs` (`winprob`).

## What the replay gained (`RoundReplay.Version` 2, codec format 2)

The parser reads these for the replay only, so `DemoFileDemoParser.Version` stays at 9. Bumping the replay's version (`-g2`) re-analyzes stored demos without invalidating the trainer's feature cache.

- **Economy** (`ReplayEconomy`). For each player: equipment value, money, armor, helmet and kit.
  - **Sampling window.** The alive players are sampled for 10 s after freeze end. Taking a maximum over the window, not the freeze-end tick alone, catches buys made in the first seconds.
    - Equipment value and armor are the maximum over the window.
    - Money comes from `InGameMoneyServices.Account`.
  - **Tick stamp.** The events are stamped at the tick the window closes, so the event list stays in tick order.
  - **Round columns.** `RoundRecord` stores each team's equipment and buy type (`TEquipment`, `CtEquipment`, `TBuy`, `CtBuy`).
- **Round-end reason** (`RoundReplay.Reason`, `RoundRecord.Reason`). The codes are in `RoundEndReasons`: 1 bombed, 7 defused, 8 Ts dead, 9 CTs dead, 12 target saved.
- **Throw origins** (`ReplayUtility.ThrowOrigin`, `ThrowTick`). They come from the grenade projectile entities' creation (`InitialPosition`, falling back to `Origin`, and `Thrower`).
  - **Pairing a throw with its detonation.** A throw is paired to its detonation by entity. A fire has its own entity (`CInferno`), so it is paired by thrower instead: the latest unused throw before it.
  - **Struct pitfall.** `parser.EntityEvents` and its members are structs. Subscribe through `parser.EntityEvents.CSmokeGrenadeProjectile.Create += …` directly. Subscribing through a local copy (`var e = parser.EntityEvents;`) compiles, but it never fires.
  - **Drawing.** `RoundScenePainter` draws the flight as a dashed line with a moving dot, so the Match replay shows it too.

Demos stored before this have no economy or throw origins until they are re-analyzed (Overview's re-analyze button; it needs the `.dem`).

## Buy types (`BuyType`)

| Buy | Rule |
| --- | --- |
| Pistol | rounds 1 and 13 (the first of each half; overtime isn't special-cased) |
| Eco | average equipment per player under $1,500 |
| Force | $1,500 to $3,500 |
| Full | $3,500 and up |

A round without economy data has no buy type. It still counts under "All buys".

## Comparing rounds (`StrategyDistance`)

The first attempt used `TacticScorer` plus a penalty for planting at another site. That leaked the outcome: rounds where the Ts died before planting formed their own "No plant" cluster at 35% wins. The distance now compares only what a team *meant* to do:

- **Window.** Only the opening counts: the first 45 s for T and 30 s for CT (`StrategyRound.CompareWindow`). The recording is kept for 75 s and 40 s respectively, for playback.
- **Pairing players.** Roles are paired greedily by closest path (`MatchRoles`).
- **Path cost.** A path is compared only while both players are alive, so an early death is not counted as a different plan.
  - The cost runs from 0 below 150 u of median distance to the full amount at 900 u.
  - Pairs with under 5 s of overlap cost the maximum.
- **Utility.** Grenades are matched by kind, spot and time (`TacticScorer.Placement`, timing tolerance 3–12 s). Utility weighs 0.5 against the paths.
- **Plant.** The plant site and time are not used.

The result is 0–100, symmetric.

## Grouping (`StrategyClusterer`)

The plan was k-medoids with k chosen by silhouette. On the real data the silhouette was 0.0–0.1 for every k: the rounds form a continuum with a few dense pockets, not separate clusters. k = 2 then gave two 115-round blobs.

The clusterer instead takes pockets greedily, densest first:

- **Radius.** It is the 12th percentile of the pairwise distances, capped at 75.
- **Taking a pocket.** The round with the most neighbours within the radius becomes a medoid, and it takes those neighbours with it.
- **Stopping.** It stops at 10 groups or below 3 rounds.
- **The rest.** Leftover rounds are "unclustered", and the page shows how many.

PAM and the silhouette are kept for diagnostics.

## Ranking (`StrategyStats`)

- **Smoothed win rate.** The raw rate is shrunk toward the side and buy baseline with a Beta prior worth 5 rounds.
- **Win prob added (WPA).** The mean of (won − the model's win probability at freeze end), times n/(n+5). Strategies are ranked on it. This credits a strategy that wins more than its economy predicted, not one that is only played on full buys against ecos.
- **Without a model.** Ranking falls back to the smoothed win rate.
- **Low data.** Under 8 rounds a strategy gets a "Low data" chip.

## The plan (`PlanSynthesizer`, `PlanReplay`)

Built from the group's **winning** rounds, with the medoid's roles as the reference:

- **Paths.** Each role's path is the medoid of the matched real paths, so it is a path someone walked, not an average that cuts through walls. Only paths that stayed alive for at least 80% as long as the longest one are candidates. Without that, the plan's roles died a few seconds in.
- **Utility.** Grenades are grouped by kind and landing spot within 300 u. A group is kept if it appears in at least 50% of the winning rounds. Its time, landing and throw origin are medians.
- **Plant.** The most common site, with the median plant time and position.
- **Playback.** `PlanReplay.From` turns the plan into a synthetic `RoundReplay` so the existing `RoundScenePainter` draws it. Roles are interpolated, they face where they move, and they hold their position after the path ends.

Names come from `StrategyNamer`:
- **T side:** "A execute · fast" (planted before 35 s), "· default" or "· late" (after 70 s); when the winning rounds mostly ended without a plant, "B pressure" (where most roles were within 1,100 u of a site at 45 s) or "Map control".
- **CT side:** the setup at 20 s, counting players within 1,100 u of each site, e.g. "2 A · 2 mid · 1 B".
- **Utility and duplicates:** a utility summary is appended, and duplicate names are numbered.

Bombsite centres are the median plant position per site over the corpus (`SiteCenters`).

## The other side's response (`StrategyResponse`)

Each `StrategyRound` also keeps the other side's paths over the same window (`Opponents`). It is cut at query time from the stored replay, so no re-analysis is needed. From those, `ResponseSynthesizer` builds what the other side most often did against the strategy:

- **The typical response.** The response is synthesized like a plan (`PlanSynthesizer` with `fromWinners: false`), from **all** the strategy's rounds, won or lost.
  - Its reference is the medoid of the other side's openings.
  - Its roles are named "CT 1" to "CT 5" (or "T 1" to "T 5").
  - It is named the way that side's own strategies are, e.g. "2 A · 1 mid · 2 B".
  - It can play back next to the plan ("Show typical CT paths", off by default); its SteamIDs start after `PlanReplay.OpponentIds`.
  - **Why it is off by default.** The typical paths are built separately from the plan, so they don't react to it. In playback, CTs and Ts walked past each other with no fight, which suggested meetings that never happen. The heat (below) is what the other side really did at each second, so it is the default.
- **Positions and rotations** (`RotationFinder`):
  - A player is *at* a site while within `StrategyNamer.OnSite` (1,100 u) of its median plant spot for at least 1.5 s. On Mirage that includes approaches like B apartments.
  - A first stay that starts at the freeze end and lasts under 8 s is the walk out of a spawn near a site, so it is dropped.
  - A rotation is a stay at one site followed by a stay at the other. It is timed by when the player was last at the first site and first at the second.
  - The response card lists each role's first site: "at" when they got there within the 20 s setup, "reaches … at" when later.
- **Rotation statistics** (`RotationStats`), over all the strategy's rounds:
  - how many rounds had at least one rotation (for a T execute, only rotations *to* its plant site count);
  - when the first player left (median), and how many players rotated on average;
  - the strategy's win rate with and without a rotation.

  On the top Mirage full-buy A execute (10 rounds), the CTs rotated to A in 8 of them, the first leaving at 0:15 (median), 1.5 players on average.
- **Heat, the default view.** "Where CTs are" (or "Where Ts are") shows where the other side's living players stood in every round of the strategy, pooled over ±1 s around the current second so it doesn't flicker. That is where they are statistically likely to be at that moment. "T in wins" is the strategy's own side in its winning rounds. The choice is saved in `strategies-heat`.
- **Fights.** Crosses mark where players died in the strategy's real rounds over the last 3 s, fading with age, orange for Terrorists and blue for CTs (`StrategyRound.Deaths`, cut from the replay's kills). A legend under the map says what the heat and crosses are at the current second.

## Nicknames

A strategy can be given a name to remember it by ("Rename"). Strategies are found again on every load, and new demos change them, so a nickname is saved with the rounds the strategy had when it was named.

- **Storage.** Nicknames are kept in the `strategy-nicknames` setting, per map and side, by demo content hash and round number, so re-analysis doesn't lose them (`Data/StrategyNicknameStore`).
- **Finding the strategy again.** On load, `StrategyNicknames.Match` gives each nickname to the strategy holding the largest share of its rounds, at least half of them. Ties go to the larger overlap; each strategy takes one nickname and each nickname one strategy.
- **Across buy filters.** A nickname applies under any buy filter where its rounds come together.
- **When its rounds split up.** A nickname whose rounds have spread over several strategies shows nowhere but stays saved.
- **On the page.** The generated name stays under the nickname in the list and in the summary. An exported plan's file name uses the nickname.

## Win-probability model (`Gloria.Ml/WinProbability`)

- **Snapshots.** One snapshot every 2 s from freeze end to round end (`WinState`, schema version 1). It has 23 map-agnostic features:
  - seconds since freeze end; whether the bomb is planted, and seconds since the plant;
  - per team: alive count, summed health, and freeze-end equipment of the living;
  - CT kits alive;
  - utility used per team and kind;
  - per team: players within 800 u of A and of B;
  - the bomb's distance to the nearest site.
  - Unknown values (no economy) are NaN.
- **Training.**
  - The model is a FastTree binary classifier whose label is "Terrorists won" (60 trees, 6 leaves, at least 400 examples per leaf).
  - Each row is weighted 1/snapshots of its round, so long rounds don't dominate.
  - Evaluation is leave one demo out.
- **Regularization.** With the defaults (more leaves, smaller leaves) the model was over-confident at the extremes: AUC 0.806, Brier 0.191. The settings above fixed that.
- **Measured on 41 demos** (895 rounds, 29,741 snapshots):
  - Pooled AUC 0.829 and Brier 0.170. Per demo, the AUC is 0.831 ± 0.064.
  - It is well calibrated: within 2–7 points in every decile, for example 94.7% predicted against 93.6% won in the top bin.
  - At freeze end, Ts with ≥ $10k more equipment than the CTs win 80% (predicted 75%), and with ≥ $10k less they win 28% (predicted 26%).
- **In the app.**
  - `Services/WinModelTraining` keeps the model in `<data folder>\models\winprob\` (`manifest.json` plus `model.zip`; a schema mismatch is refused).
  - It retrains in the background after imports once there are 300 rounds and the corpus has grown by 5% or more.
  - Below 300 rounds there is no model, and the page says so.
- **Trainer.** `dotnet run --project tools/Gloria.Trainer -c Release -- winprob` imports every `.dem` under `_demos/` (subfolders included) into `artifacts/training/strategies.db`. `--db <path>` reads an existing database instead. It writes the model to `artifacts/training/winprob/` and a report with calibration and every map's full-buy strategies to `artifacts/training/winprob.md`.

## The page

- **Header.** A map picker, T/CT, and a buy type (Full buy, the default; Force, Eco, Pistol or All). The choices are saved in `strategies-map`, `strategies-side` and `strategies-buy`.
- **Strategy list.** Ranked strategies with rounds, win %, expected % and WPA.
- **Plan on the radar.** Play, speed (1/2/4×) and scrubbing. The role paths are faint, and upcoming utility is a dashed circle.
  - By default a heat layer shows where the other side was at the current second, with crosses for recent deaths.
  - The other side's typical paths can be shown as well.
- **Response card.** Where each of the other side's players started, who rotated when, and how often they rotated over the strategy's rounds.
- **Example rounds.** Each one opens the Match replay.
- **Export plan.** Writes the plan as `TacticRecording` JSON into `Documents\Gloria\Plans`. That is the format the Trainer's `tactic` command scores against.
- **Dev hooks.** These apply before a capture:
  - `GLORIA_STRATEGY_PICK=<n>` selects the n-th strategy;
  - `GLORIA_STRATEGY_NAME=<text>` nicknames it;
  - `GLORIA_STRATEGY_AT=<seconds>` sets the playback position;
  - `GLORIA_STRATEGY_HEAT=ours`, `theirs` or `off` picks the heat;
  - `GLORIA_STRATEGY_PATHS=1` shows the other side's typical paths.

## Limits

- **Correlation, not causation.** A strategy that wins more than expected may be played by better teams. WPA removes the economy, not the skill gap.
- **Small corpus.** With 5–15 demos per map most groups are small, so read the round counts and the Low data chips.
- **Who played.** Pro demos (e.g. `_demos/donk/`) count like anyone else's once imported.
