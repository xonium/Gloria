# Investigation: a tactics builder with a score

The idea: friends on one CS2 server type a command to **record** a tactic (everyone's movement, and the smokes,
flashes and molotovs they throw). Later, `replay <name>` lets them **re-enact** it: each player takes a role, the
game shows where to go and when to throw, and the run is **scored** out of 100 (everything in place and on time =
100).

This looked at two ways to build it:
- **A**, a server plugin (CounterStrikeSharp on a dedicated server).
- **B**, no server mods at all: Gloria on the host's PC drives the host's CS2.

Measured 2026-12-07 on CS2 build 14201 (1.42.0.1), on a local server on de_mirage with one human and four bots,
through the Trainer's `console` command and throwaway spikes in `artifacts/tactics/` (not committed). Nothing here
was tried with a second human yet; see Open questions.

## Findings

1. **Chat reaches the host's console, so commands work without a plugin.**
   - With `log on` and `sv_logecho 1` (neither is a cheat), every chat line is printed as a server log line, which the
     VConsole socket delivers like any other line:
     `L 12/07/2026 - 16:52:03: "Xoni<0><[U:1:20628837]><CT>" say "!record test2"`.
   - The line names the player's slot, SteamID and team, so Gloria can parse `!record`, `!stop`, `!replay`, `!role`
     from anyone on the server. Only the host's own chat was tried. A friend's chat is logged the same way on a
     server, but that is still to be seen (Open questions).
   - `say <text>` from the host's console reaches everyone as the host's chat.

2. **The log reports every grenade throw and where it went off.**
   - On release: `"Xoni<…>" sv_throw_smokegrenade <x y z> <0 0 0> <vx vy vz> <600 795 0> 45 3`, which is the
     projectile's start, velocity and spin. `sv_throw_flashgrenade` is the same.
   - When it goes off: `"Xoni<…>" threw smokegrenade [-1345 -2451 -214]` (a flash adds its entity index), and
     `blinded for 4.34 by …` for each player it blinds.
   - The log's clock has only whole seconds, but the line reaches Gloria within a frame, so Gloria can timestamp it
     itself.
   - `sv_throw_smokegrenade` is only a log line, not a command ("Unknown command"). `sv_rethrow_last_grenade` (a cheat)
     throws the server's last grenade again, the same way, and only that one, so the game can't replay a whole
     recording's utility by itself.

3. **Gloria can read every player's position live from the GOTV broadcast.**
   - Settings: `tv_enable_dynamic 1`, `tv_delay 0`, `tv_broadcast_keyframe_interval 1`,
     `tv_broadcast_url "http://127.0.0.1:8765/gloria"` (in quotes: unquoted, `//` starts a comment and the URL becomes
     `http:`), `tv_enable 1`, `tv_broadcast 1`. SourceTV starts without a map reload.
   - CS2 then POSTs a `start` fragment, and a `full` plus a `delta` every second, to
     `<url>/<token>/<n>/start|full|delta`, with the tick, tick rate and map in the query string.
   - A 40-line Python relay that stores the POSTs and answers `/sync` and GETs (holding a GET until its fragment
     arrives) was enough for DemoFile.Net 0.45's `HttpBroadcastReader`. It printed all five players' positions every
     second.
   - A `setpos` showed up 2–3 s later, and a smoke's detonate event about 1 s after the log line.
   - The relay must be up when the broadcast starts: the `start` fragment wasn't sent again over 2 minutes, so a
     relay that restarts needs `tv_broadcast 0`/`1`.
   - Turning the broadcast on caused one 414 ms frame on the host. Later frames weren't measured.
   - The same reader would work against a dedicated server, so B's live view doesn't depend on a lobby.

4. **A bot can be moved along a path at 32 Hz as a guide.**
   - Under `bot_stop 1`, `ent_fire <pawn> SetAbsOrigin "x y z"` sent straight on the VConsole socket at 32 Hz moved the
     bot on every second tick: 192 of 192 moves showed up in the broadcast.
   - `VConsoleClient.SendAsync` waits 250 ms after each command, so a ghost needs a sender without that wait.
   - As CLAUDE.md says, nothing turns a standing bot, so a ghost faces one way and slides without walking animations.
     How that looks to a player wasn't judged.
   - Coordinates must be formatted with the invariant culture: `-1600,0` put the bot at x = 0.
   - Other in-game markers: the overlay commands (`ent_text`, `debugoverlay_*`, `sv_debug_overlays_broadcast`) are
     cheats and need each client to opt in. `cl_sim_grenade_trajectory` draws only for the host. Not tried: placing a
     visible entity at a landing spot.

5. **Hosting.**
   - B runs on whatever server the host's game is: a local `map` server or a "Practice with friends" lobby, where the
     party leader's game hosts.
   - It needs `sv_cheats 1` for the ghosts and the round setup. The log and the broadcast work without it.
   - Not checked yet: that a lobby host's console accepts all of this with friends connected (Open questions).
   - A, the plugin, needs a dedicated server:
     - The server is a SteamCMD install of app 730, about 60 GB according to Valve's wiki, so it wasn't installed on
       this PC (76 GB free).
     - Friends outside the LAN need a GSLT (`+sv_setsteamaccount`) and an open port.
     - Metamod:Source plus CounterStrikeSharp (.NET 8) is set up by editing `gameinfo.gi`. Every guide found is for
       dedicated servers; nothing says it loads in a listen server.
   - Precedents for A:
     - SCL's bot replay (`.record`, `.storereplay`) and BotMimic: record yourself and let a bot play it.
     - DemoTracer: a demo played back by bots, through CSS.
     - MatchZy: spawns a smoke projectile with a given position and velocity, through a native function found by
       signature (which can break when CS2 updates).

6. **Scoring works on real rounds.**
   - The prototype `Core/Tactics/TacticScorer` compares an attempt with its plan (both `TacticRecording`s: each
     role's path every 0.25 s from t0, and the utility by where and when it went off).
   - Utility 60:
     - A grenade is matched to a planned one of the same kind thrown by the same role.
     - Points fall linearly with distance: for smokes and fires, full within 64 u and none from 256 u; for flashes, 150
       to 600 u.
     - They also fall with timing: full within ±1 s, none from ±4 s.
     - The two are multiplied.
   - Movement 30: per role, the distance to the plan every second (full within 100 u, none from 500 u).
   - Finish 10: where each role ended (64 to 300 u).
   - A plan without grenades scores on movement and finish alone.
   - `Gloria.Trainer -- tactic <demo> <round> t 30` cut a 30 s T-side recording from a real match. Scoring other rounds
     of that match against it:

     | Round | Score | Utility | Movement | Finish |
     | --- | --- | --- | --- | --- |
     | 3 (the same round) | 100 | 60 | 30 | 10 |
     | 4 | 25 | 19.1 | 6.4 | 0 |
     | 5 | 6 | 0 | 5.7 | 0.3 |
     | 8 | 3 | 0 | 3.4 | 0 |

     In round 4 the team repeated the opening flashes: one landed 50 u off and on time (100 %), the next 214 u off and
     1.9 s late (59 %).
   - The tolerances are a first guess. They need a group re-enacting a tactic, once carefully and once carelessly.

## A against B

| | A: plugin on a dedicated server | B: Gloria on the host's PC |
| --- | --- | --- |
| Hosting | A dedicated server, GSLT, open port | Whoever hosts; nothing to install but Gloria |
| Commands in chat | Yes | Yes, through the server log (finding 1) |
| Live positions | Every tick, in the plugin | Every second, 1–3 s late (finding 3) |
| Utility | Exact throws; can re-throw a whole plan | Throw and detonation lines; only the last grenade re-throws |
| Guides in game | Ghost bots, entities, center HUD text | Ghost bots at 32 Hz, chat cues |
| Maintenance | Metamod and CSS break on CS2 updates; signatures | Only console commands and the broadcast format |
| Reuse of Gloria | Format and scorer as a shared .NET 8 library | Parser, replays, radar drawing, scorer, VConsole |

## Recommendation

Start with **B**. Everything it needs was shown to work, except a friend in the loop. It needs no server and reuses
what Gloria has.

1. **Commands.** Gloria, with the host's CS2 connected, turns on the log and listens for:
   - `!record <name>`: restarts the round with a short freeze time, so t0 = the freeze end for everyone.
   - `!stop`
   - `!replay <name>`
   - `!role <n>`
   - `!list`
2. **Recording.** Recording is the broadcast, read live into a `TacticRecording`, with each grenade's moment and place
   from the log or the broadcast's detonate events. A SourceTV file isn't needed; Gloria can still keep one.
   Recordings live in Gloria's database, are drawn on the radar like a round replay (`RoundScenePainter`), and can be
   shared as JSON.
3. **Replay.** Gloria restarts the round, assigns roles (by SteamID, then in order), and puts one ghost bot per role
   that follows the plan's path. Chat cues come a few seconds ahead ("B: smoke window in 3"). The live reader scores
   as the run goes. At the end, `say` posts the score and the worst-matched grenade, and Gloria shows plan against
   attempt on the radar.
4. **A later**, if groups want it on a shared server: the same recording format and scorer in a .NET 8 library that a
   CounterStrikeSharp plugin uses.

Rough effort for B, after the open questions:
- Relay, live reader, log parsing and commands: 1–2 weeks.
- Replay with ghosts, cues and live score: 1–2 weeks.
- A Tactics page (library, radar of plan against attempt, best scores): about a week.
- Then tuning with real groups.

A, as a separate plugin with its own hosting, is 2–3 weeks more.

## Open questions (need a second player)

- Does a friend's chat appear in the host's console as a log line, in a local `map` server and in a "Practice with
  friends" lobby?
- Does a lobby host accept `sv_cheats 1`, `tv_enable_dynamic`, `tv_broadcast` and `bot_add` with friends connected?
  Can friends join a local `map` server at all (without a lobby, `connect` needs the host's address)?
- How does a sliding ghost bot look on a friend's screen at 32 Hz? Does the broadcast make the host's game stutter
  over a whole run?
- The scorer's tolerances, from careful and careless re-enactments.

## Built in this spike

- `src/Gloria.Core/Tactics/TacticRecording.cs`, `TacticScorer.cs`, with tests in
  `tests/Gloria.Core.Tests/Tactics/TacticScorerTests.cs`.
- `Gloria.Trainer -- tactic <demo> <round> [t|ct] [seconds] [--out file]` cuts a recording.
  `tactic <recording.json> <demo> <round>` scores a round against one.
- Not committed, in `artifacts/tactics/`: the Python relay (`relay_spike.py`), the live reader and ghost mover
  (`LiveSpike/`), and the console logs of each test.
