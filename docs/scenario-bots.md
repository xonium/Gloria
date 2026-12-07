# Spike: bots that fight back in Replay scenario

Replay scenario puts the opponents on a practice server as bots under `bot_stop 1`: they stand where they stood and
never shoot. This spike looked at what CS2 (build 14201) allows instead, so a modal like Record clip's can offer a
choice. Measured 2026-12-07 on de_mirage, one AK bot placed 350 units from the player, facing them, as
`Cs2Launcher.PlayScenarioAsync` places it. Each test was recorded with SourceTV and read with
`Gloria.Trainer -- pawns <demo> <every N ticks>`, which now prints every pawn over time with each shot, hit and death.

## What exists

`find bot_` lists, among others: `bot_stop` (`<1|all|not_bomber|t|ct>`), `bot_freeze`, `bot_dont_shoot`,
`bot_zombie` (idle, no attack), `bot_ignore_players`, `bot_ignore_enemies`, `bot_difficulty` (0 easy … 3 expert,
for bots added after it), `sv_auto_adjust_bot_difficulty`, `bot_crouch`, `bot_walk`, `bot_allow_grenades` and the
other `bot_allow_*`, `bot_knives_only`/`pistols_only`/`snipers_only`, `bot_max_vision_distance_override`,
`bot_max_visible_smoke_length` (200: bots see through up to 200 units of smoke), `bot_chatter`, and
`mp_bot_ai_bt`, which drives bots with a behavior tree file. There is no `bot_dont_move`, whatever guides say.
Also there: `mp_damage_headshot_only`, `mp_damage_scale_{t,ct}_{head,body}`, `sv_infinite_ammo`.

## Findings

1. **A placed bot let go stays put until it has fought.** `bot_stop 0` alone (the default, C++ bot AI): the bot turned,
   sprayed and killed the player from the spot it was put on (`ent_fire SetAbsOrigin`), with no jump back. Only after
   the kill did it walk off to wherever its own goals took it. The "jumps back" in CLAUDE.md didn't reproduce.
2. **`bot_freeze 1` holds the bot but also stops it shooting.** With `bot_stop 0` it stood for 10 s facing the
   player at 350 units, never turned and never fired. So it isn't "hold and shoot".
3. **A behavior tree holds and shoots.** `mp_bot_ai_bt "scripts/ai/gloria/bt_hold.kv3"`, set before `bot_add`, with
   a tree that is CS2's deathmatch tree minus buying, investigating, hunting and `action_combat_positioning` (the
   node that strafes in a fight): the bot stayed exactly on its spot through three kills of the player, turning,
   aiming and spraying (mostly stomach and chest at that range). The tree is a text KV3 file. It doesn't have to be
   in the CS2 install: `mp_bot_ai_bt` takes an absolute path (forward slashes, spaces allowed, in quotes), and so do
   the tree's `config` and its `subtree` `file`s. That was checked by effect: from an outside folder, a tree held
   the bot after its kill, a vision module with a 100-unit range kept it from ever firing, and a config with 3 s
   reactions delayed its first shot by 2.9 s. A path that doesn't exist falls back to the C++ AI (the bot walks
   off), with no error in the console. A bot keeps its tree after `mp_bot_ai_bt` is set back to `""`, so it can
   be cleared once the bots are added, and later bot games in the same session aren't affected.
   `mp_bot_ai_bt_clear_cache` reloads changed files. The game ships
   trees for deathmatch, armsrace, retakes, rush and practice (`scripts/ai/*/bt_default.kv3`) and modules in
   `scripts/ai/modules/`; none of them holds a spot. A copy of the test tree is in `artifacts/bt/gloria/`
   (not committed).
4. **The tree's config sets skill.** `config = "…/bt_config.kv3"` holds nine levels (low, fair, normal, tough, hard,
   very_hard, expert, elite, plus default) with `reaction_time` (0.5 s down to 0.12 s), aim acquisition and tracking
   times, and burst lengths per weapon class. A config of our own was read: setting every `reaction_time` to 0
   took 0.48 s off the first shot. The stock vision module sees enemies only within 1500 units
   (`decorator_picker_nearby cutoff_distance`); our own module can see farther (4000 was tried).
5. **The first engagement is late: 1.5 to 2.3 s.** From `bot_stop 0` (or `bot_ignore_players 0` after an early
   release) to the first shot took 145–147 ticks (2.3 s) with the stock tree at hard and at expert alike, 116
   with no reaction time, 96–99 with no reaction time and no acquisition time, and 96 with a vision module
   without the reaction-time decorators. A bot already engaged reacts in about 0.5 s (to the player respawning
   in its view). Moving the player at release didn't change it. A player teleported into view of a bot that was
   released earlier got its first hit 1.6 s later. So a bot that wakes up spends about 1.5 s before it fights, and
   none of the tree's settings removes that. Not found: what it waits for.

## What that allows in the modal

- **Stand still** (today): `bot_stop 1`.
- **Hold and shoot**: our behavior tree plus `bot_stop 0` once everyone is placed. The three KV3 files (tree,
  vision, config) can live in Gloria's data folder; nothing is written to the CS2 install. Set `mp_bot_ai_bt` to
  the tree before adding the bots and back to `""` after. Difficulty would be our own config, so the modal could
  offer a reaction time in plain terms rather than CS2's level names.
- **Play freely**: `bot_stop 0` with the C++ AI: they fight from their spots, then roam. No files needed.
- **Difficulty**: `bot_difficulty` for Play freely; our config's levels for Hold and shoot.
- Cheap toggles that exist (not measured here): `mp_damage_headshot_only 1`, `bot_crouch 1`,
  `sv_infinite_ammo 2`, stopping respawns of the bots' side (`mp_respawn_on_death_t 0`) once they are placed.

The open problem is finding 5. If the duel starts the moment the scenario is set up, the player gets about 1.5 s to shoot
before a bot answers, whatever the difficulty. That suits holding an angle against a peek, but it isn't a fair
duel. Keeping the player out of sight (under the map) while released bots wake up didn't help (finding 5). Still
untried: other placements of the release, other tree nodes for vision (`sensor_shape_*`), and the C++ AI's own
reaction (the free bot of finding 1 was not timed from a marker). Short of that, the status line can say so, or
the scenario can start with a countdown.

## Built

The scenario options modal offers Stand still, Hold and shoot and Play freely, with a difficulty (Easy, Normal,
Hard, Expert) when the bots fight back. Hold and shoot writes three files to `<data folder>\bots\`
(`Core/Game/BotBehaviorFiles`): the tree, the vision module (4000 units) and a config whose nine levels all carry
the chosen difficulty, copied from CS2's fair, normal, very_hard and elite. `mp_bot_ai_bt` points at them while the
bots are added and is cleared after. Play freely sets `bot_difficulty` and leaves the tree empty. Either way the
bots stay under `bot_stop 1` until everyone is placed and the smokes are thrown, then
`mp_respawn_on_death_<their side> 0` and `bot_stop 0` let them go. Checked through the app (Replay scenario,
Accept, CS2 started cold) with four opponents and two smokes on Mirage: the bots held and the player was killed and
respawned at CT spawn. With the generated Hard files, one bot held its spot, killed the player and stayed dead
after `bot_kill`.

Once, a CS2 that had run for an hour of these tests stopped responding right after a scenario was set up (window
not responding, no CPU use, no dump). It didn't happen again after a restart with the same scenario. Its cause
isn't known.
