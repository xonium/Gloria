using System.Numerics;
using DemoFile;
using DemoFile.Game.Cs;
using Gloria.Core.Metrics;

namespace Gloria.Core.Ingestion;

/// <summary><see cref="IDemoParser"/> built on the managed DemoFile.Net parser.</summary>
public sealed class DemoFileDemoParser : IDemoParser
{
    // Entity flag set while the player stands on the ground (FL_ONGROUND).
    private const uint OnGroundFlag = 1;

    // 5: the first live round is no longer dropped when the match start is announced during it.
    // 6: hurt events carry the victim's remaining health, for damage per round.
    // 7: fire events carry the shooter's consecutive-shot counter, for sprays.
    // 8: a round the demo ends in the middle of is kept, without a winner.
    // Grenade and bomb events and the HasBomb flag were added later without a bump: they only feed the round replay,
    // which has its own version (RoundReplay.Version), so the trainer's cached features stay valid. So were grenade
    // throws, the freeze-end economy and the round end reason on RoundInfo, for the round replay and Strategies.
    public int Version => 9;

    public async Task<ParsedDemo> ParseAsync(Stream demo, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var parser = new CsDemoParser();
        var mapName = "";
        var players = new Dictionary<ulong, PlayerInfo>();
        var events = new List<DemoEvent>();
        var timeline = new PlayerTimelineBuilder();
        var rounds = new RoundTracker();

        // Fire events whose shot counter is read once the tick's entity updates have arrived.
        var pendingFires = new List<(int EventIndex, CCSPlayerPawn Pawn)>();
        // Reused by every sample: a demo has over a hundred thousand of them.
        var tracked = new List<(CCSPlayerController Controller, CCSPlayerPawn Pawn, int Index)>(12);

        int Tick() => parser.CurrentDemoTick.Value;

        // parser.GameRules throws until the game rules proxy entity has been created.
        var hasGameRules = false;
        parser.EntityEvents.CCSGameRulesProxy.Create += _ => hasGameRules = true;
        bool IsWarmup() => !hasGameRules || parser.GameRules.WarmupPeriod;

        ulong? SteamIdOf(CCSPlayerController? player)
        {
            if (player is not { SteamID: not 0 })
            {
                return null;
            }

            players.TryAdd(player.SteamID, new PlayerInfo(player.SteamID, player.PlayerName));
            return player.SteamID;
        }

        parser.DemoEvents.DemoFileHeader += header => mapName = header.MapName;
        parser.Source1GameEvents.RoundAnnounceMatchStart += _ =>
        {
            events.Add(new MatchStartEvent(Tick()));
            rounds.MatchStart(Tick());
        };
        parser.Source1GameEvents.RoundStart += _ =>
        {
            events.Add(new RoundStartEvent(Tick()));
            rounds.Start(Tick(), IsWarmup());
        };
        parser.Source1GameEvents.RoundFreezeEnd += _ =>
        {
            events.Add(new RoundFreezeEndEvent(Tick()));
            rounds.FreezeEnd(Tick());
        };
        parser.Source1GameEvents.RoundEnd += e =>
        {
            events.Add(new RoundEndEvent(Tick(), (Team)e.Winner, e.Reason));
            rounds.End(Tick(), (Team)e.Winner, e.Reason);
        };
        parser.Source1GameEvents.WeaponFire += e =>
        {
            if (SteamIdOf(e.Player) is { } shooter)
            {
                if (e.Player?.PlayerPawn is { } pawn)
                {
                    pendingFires.Add((events.Count, pawn));
                }

                events.Add(new WeaponFireEvent(Tick(), shooter, e.Weapon));
            }
        };
        parser.Source1GameEvents.PlayerHurt += e =>
        {
            if (SteamIdOf(e.Player) is { } victim)
            {
                events.Add(new PlayerHurtEvent(Tick(), victim, SteamIdOf(e.Attacker), e.Weapon, e.DmgHealth, e.Hitgroup, e.Health));
            }
        };
        parser.Source1GameEvents.PlayerBlind += e =>
        {
            if (SteamIdOf(e.Player) is { } victim && e.BlindDuration > 0)
            {
                events.Add(new PlayerBlindEvent(Tick(), victim, SteamIdOf(e.Attacker), e.BlindDuration));
            }
        };
        parser.Source1GameEvents.PlayerDeath += e =>
        {
            if (SteamIdOf(e.Player) is { } victim)
            {
                events.Add(new PlayerDeathEvent(Tick(), victim, SteamIdOf(e.Attacker), e.Weapon, e.Headshot));
            }
        };

        WireReplayEvents(parser, events, Tick, SteamIdOf, out var settleDroppedBomb);
        var economy = new EconomyWindow();
        parser.Source1GameEvents.RoundFreezeEnd += _ => economy.Open(Tick());
        parser.Source1GameEvents.RoundEnd += _ => economy.Close(events, Tick());

        // Sample after every command; a tick can span several commands, so later ones overwrite the row.
        parser.OnCommandFinishPersistent = () =>
        {
            ResolveShotCounters(events, pendingFires);
            settleDroppedBomb();
            if (IsWarmup())
            {
                return;
            }

            economy.Sample(parser, Tick(), events);

            SampleTick(parser, timeline, Tick(), tracked);
        };

        var reader = DemoFileReader.Create(parser, demo);
        if (progress is not null)
        {
            reader.OnProgress = p => progress.Report(p.ProgressRatio);
        }

        await reader.ReadAllAsync(cancellationToken);
        economy.Close(events, parser.CurrentDemoTick.Value);
        rounds.Finish(parser.CurrentDemoTick.Value);
        ResolveShotCounters(events, pendingFires);

        foreach (var player in parser.PlayersIncludingDisconnected)
        {
            SteamIdOf(player);
        }

        if (!timeline.HasNetworkedVelocity())
        {
            timeline.DeriveVelocityFromPositions(CsDemoParser.TickRate);
        }

        progress?.Report(1.0);
        return new ParsedDemo(
            mapName,
            CsDemoParser.TickRate,
            parser.TickCount.Value,
            [.. players.Values],
            timeline.Build(),
            rounds.Rounds,
            events);
    }

    /// <summary>
    /// Fills in the shooter's <c>m_iShotsFired</c> on fire events. The game event can arrive before the pawn's update
    /// for the same tick, so the counter is read after the command, when it includes the shot.
    /// </summary>
    private static void ResolveShotCounters(List<DemoEvent> events, List<(int EventIndex, CCSPlayerPawn Pawn)> pending)
    {
        foreach (var (eventIndex, pawn) in pending)
        {
            if (events[eventIndex] is WeaponFireEvent fire)
            {
                events[eventIndex] = fire with { ShotsFired = pawn.IsActive ? pawn.ShotsFired : null };
            }
        }

        pending.Clear();
    }

    private static void SampleTick(
        CsDemoParser parser,
        PlayerTimelineBuilder timeline,
        int tick,
        List<(CCSPlayerController Controller, CCSPlayerPawn Pawn, int Index)> tracked)
    {
        tracked.Clear();
        // Map entity slots to local player indexes first, so spotted masks can be resolved.
        Span<int> localBySlot = stackalloc int[128];
        localBySlot.Fill(-1);
        foreach (var controller in parser.PlayersIncludingDisconnected)
        {
            if (controller.SteamID == 0 || controller.PlayerPawn is not { IsActive: true } pawn)
            {
                continue;
            }

            var index = timeline.IndexOf(controller.SteamID);
            var slot = (int)controller.EntityIndex.Value - 1;
            if (slot >= 0 && slot < localBySlot.Length)
            {
                localBySlot[slot] = index;
            }

            tracked.Add((controller, pawn, index));
        }

        if (tracked.Count == 0)
        {
            return;
        }

        timeline.BeginTick(tick);
        var seconds = parser.CurrentGameTick.Value / (float)CsDemoParser.TickRate;
        foreach (var (controller, pawn, index) in tracked)
        {
            timeline.Set(index, ReadState(controller, pawn, tick, seconds), SpottedBy(pawn, localBySlot));
        }
    }

    /// <param name="seconds">Game time of the sample, in seconds.</param>
    private static PlayerTickState ReadState(CCSPlayerController controller, CCSPlayerPawn pawn, int tick, float seconds)
    {
        var origin = pawn.Origin;
        var velocity = pawn.Velocity;
        var angles = pawn.EyeAngles;
        var duck = pawn.MovementServices?.DuckAmount ?? 0f;
        var viewOffset = pawn.ViewOffset.Z;
        var punch = AimPunchAt(pawn, seconds);
        var eyeHeight = viewOffset > 0
            ? viewOffset
            : PlayerTickState.StandingEyeHeight - duck * (PlayerTickState.StandingEyeHeight - PlayerTickState.CrouchingEyeHeight);

        return new PlayerTickState(
            tick,
            controller.SteamID,
            new Vector3(origin.X, origin.Y, origin.Z),
            new Vector3(velocity.X, velocity.Y, velocity.Z),
            angles.Yaw,
            angles.Pitch,
            pawn.ActiveWeapon?.AttributeManager.Item.Name ?? "",
            pawn.IsAlive,
            (Team)controller.CSTeamNum,
            eyeHeight,
            pawn.IsScoped,
            (pawn.Flags & OnGroundFlag) != 0,
            duck > 0.5f,
            pawn.Health,
            punch.Y,
            punch.X,
            CarriesBomb(pawn));
    }

    private static bool CarriesBomb(CCSPlayerPawn pawn)
    {
        foreach (var weapon in pawn.Weapons)
        {
            if (weapon is CC4)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Grenade and bomb events, for the round replay. <paramref name="settleDroppedBomb"/> runs after every command: it
    /// moves the latest <see cref="BombAction.Dropped"/> event to where the bomb lies, since it falls or is thrown.
    /// </summary>
    private static void WireReplayEvents(
        CsDemoParser parser,
        List<DemoEvent> events,
        Func<int> tick,
        Func<CCSPlayerController?, ulong?> steamIdOf,
        out Action settleDroppedBomb)
    {
        ulong? PawnOwner(CCSPlayerPawn? pawn) => steamIdOf(pawn?.Controller as CCSPlayerController);
        static Vector3 At(float x, float y, float z) => new(x, y, z);
        Vector3? PawnAt(CCSPlayerPawn? pawn) => pawn is { IsActive: true } ? At(pawn.Origin.X, pawn.Origin.Y, pawn.Origin.Z) : null;

        void Grenade(CCSPlayerController? player, GrenadeKind kind, GrenadePhase phase, int entity, float x, float y, float z) =>
            events.Add(new GrenadeEvent(tick(), steamIdOf(player), kind, phase, entity, At(x, y, z)));

        var g = parser.Source1GameEvents;
        g.SmokegrenadeDetonate += e => Grenade(e.Player, GrenadeKind.Smoke, GrenadePhase.Start, e.Entityid, e.X, e.Y, e.Z);
        g.SmokegrenadeExpired += e => Grenade(e.Player, GrenadeKind.Smoke, GrenadePhase.End, e.Entityid, e.X, e.Y, e.Z);
        g.HegrenadeDetonate += e => Grenade(e.Player, GrenadeKind.HE, GrenadePhase.Start, e.Entityid, e.X, e.Y, e.Z);
        g.FlashbangDetonate += e => Grenade(e.Player, GrenadeKind.Flash, GrenadePhase.Start, e.Entityid, e.X, e.Y, e.Z);
        g.DecoyStarted += e =>
            events.Add(new GrenadeEvent(tick(), PawnOwner(e.PlayerPawn), GrenadeKind.Decoy, GrenadePhase.Start, e.Entityid, At(e.X, e.Y, e.Z)));
        g.DecoyDetonate += e => Grenade(e.Player, GrenadeKind.Decoy, GrenadePhase.End, e.Entityid, e.X, e.Y, e.Z);

        // inferno_startburn names no thrower, but the fire entity is owned by the thrower's pawn.
        g.InfernoStartburn += e =>
        {
            var owner = parser.GetEntityByIndex<CInferno>(new CEntityIndex((uint)e.Entityid))?.OwnerEntity as CCSPlayerPawn;
            events.Add(new GrenadeEvent(tick(), PawnOwner(owner), GrenadeKind.Fire, GrenadePhase.Start, e.Entityid, At(e.X, e.Y, e.Z)));
        };
        g.InfernoExpire += e => Grenade(null, GrenadeKind.Fire, GrenadePhase.End, e.Entityid, e.X, e.Y, e.Z);
        g.InfernoExtinguish += e => Grenade(null, GrenadeKind.Fire, GrenadePhase.End, e.Entityid, e.X, e.Y, e.Z);

        // Throws: the projectile appears where it left the hand, owned by the thrower's pawn.
        void Thrown(CBaseCSGrenadeProjectile projectile, GrenadeKind kind)
        {
            var start = projectile.InitialPosition;
            var origin = start.X != 0 || start.Y != 0 || start.Z != 0
                ? At(start.X, start.Y, start.Z)
                : At(projectile.Origin.X, projectile.Origin.Y, projectile.Origin.Z);
            events.Add(new GrenadeThrowEvent(tick(), PawnOwner(projectile.Thrower), kind, (int)projectile.EntityIndex.Value, origin));
        }

        // EntityEvents and its members are structs: subscribe through the parser, never through a copy.
        parser.EntityEvents.CSmokeGrenadeProjectile.Create += p => Thrown(p, GrenadeKind.Smoke);
        parser.EntityEvents.CFlashbangProjectile.Create += p => Thrown(p, GrenadeKind.Flash);
        parser.EntityEvents.CHEGrenadeProjectile.Create += p => Thrown(p, GrenadeKind.HE);
        parser.EntityEvents.CMolotovProjectile.Create += p => Thrown(p, GrenadeKind.Fire);
        parser.EntityEvents.CDecoyProjectile.Create += p => Thrown(p, GrenadeKind.Decoy);

        char? SiteNear(Vector3? at)
        {
            if (at is not { } p || parser.PlayerResource is not { } resource)
            {
                return null;
            }

            var a = resource.BombsiteCenterA;
            var b = resource.BombsiteCenterB;
            return Vector3.DistanceSquared(p, At(a.X, a.Y, a.Z)) <= Vector3.DistanceSquared(p, At(b.X, b.Y, b.Z)) ? 'A' : 'B';
        }

        // Plants, defuses and explosions happen at the bomb, so they share the planter's position.
        Vector3? plantedAt = null;
        void Bomb(CCSPlayerController? player, CCSPlayerPawn? pawn, BombAction action, bool hasKit = false)
        {
            var at = action switch
            {
                BombAction.Defused or BombAction.Exploded or BombAction.BeginDefuse or BombAction.AbortDefuse => plantedAt ?? PawnAt(pawn),
                _ => PawnAt(pawn),
            };
            if (action == BombAction.Planted)
            {
                plantedAt = at;
            }

            var site = action is BombAction.BeginPlant or BombAction.AbortPlant or BombAction.Planted
                or BombAction.BeginDefuse or BombAction.AbortDefuse or BombAction.Defused or BombAction.Exploded
                ? SiteNear(at)
                : null;
            events.Add(new BombEvent(tick(), steamIdOf(player), action, at, site, hasKit));
        }

        g.RoundStart += _ => plantedAt = null;
        g.BombBeginplant += e => Bomb(e.Player, e.PlayerPawn, BombAction.BeginPlant);
        g.BombAbortplant += e => Bomb(e.Player, e.PlayerPawn, BombAction.AbortPlant);
        g.BombPlanted += e => Bomb(e.Player, e.PlayerPawn, BombAction.Planted);
        g.BombBegindefuse += e => Bomb(e.Player, e.PlayerPawn, BombAction.BeginDefuse, e.Haskit);
        g.BombAbortdefuse += e => Bomb(e.Player, e.PlayerPawn, BombAction.AbortDefuse);
        g.BombDefused += e => Bomb(e.Player, e.PlayerPawn, BombAction.Defused);
        g.BombExploded += e => Bomb(e.Player, e.PlayerPawn, BombAction.Exploded);
        g.BombPickup += e => Bomb(e.PlayerPawn?.Controller as CCSPlayerController, e.PlayerPawn, BombAction.PickedUp);

        CC4? bomb = null;
        var droppedIndex = -1;
        parser.EntityEvents.CC4.Create += c4 => bomb = c4;
        parser.EntityEvents.CC4.Delete += c4 =>
        {
            if (ReferenceEquals(bomb, c4))
            {
                bomb = null;
            }
        };
        g.BombDropped += e =>
        {
            droppedIndex = events.Count;
            Bomb(e.Player, e.PlayerPawn, BombAction.Dropped);
        };
        g.BombPickup += _ => droppedIndex = -1;
        g.RoundStart += _ => droppedIndex = -1;

        settleDroppedBomb = () =>
        {
            if (droppedIndex < 0 || droppedIndex >= events.Count || bomb is not { IsActive: true } c4 || c4.OwnerEntity is not null)
            {
                return;
            }

            if (events[droppedIndex] is BombEvent dropped)
            {
                events[droppedIndex] = dropped with { Position = At(c4.Origin.X, c4.Origin.Y, c4.Origin.Z) };
            }
        };
    }

    /// <summary>
    /// Reads every player's buy over <see cref="Seconds"/> after the freeze time ends, since buying goes on after it: the
    /// most their equipment was worth, the armor, helmet and kit they had, and the money they kept. Closes early at the
    /// round end.
    /// </summary>
    private sealed class EconomyWindow
    {
        public const float Seconds = 10f;

        private readonly Dictionary<ulong, (Team Team, int Value, int Money, int Armor, bool Helmet, bool Kit)> _players = [];
        private int? _freezeEnd;

        public void Open(int tick)
        {
            _players.Clear();
            _freezeEnd = tick;
        }

        public void Sample(CsDemoParser parser, int tick, List<DemoEvent> events)
        {
            if (_freezeEnd is not { } start)
            {
                return;
            }

            if (tick > start + Seconds * CsDemoParser.TickRate)
            {
                Close(events, tick);
                return;
            }

            foreach (var controller in parser.PlayersIncludingDisconnected)
            {
                if (controller.SteamID == 0 || controller.PlayerPawn is not { IsActive: true, IsAlive: true } pawn)
                {
                    continue;
                }

                var team = (Team)controller.CSTeamNum;
                if (team is not (Team.Terrorist or Team.CounterTerrorist))
                {
                    continue;
                }

                var money = controller.InGameMoneyServices?.Account ?? 0;
                _players.TryGetValue(controller.SteamID, out var seen);
                _players[controller.SteamID] = (
                    team,
                    Math.Max(seen.Value, pawn.CurrentEquipmentValue),
                    money,
                    Math.Max(seen.Armor, pawn.ArmorValue),
                    seen.Helmet || controller.PawnHasHelmet,
                    seen.Kit || controller.PawnHasDefuser);
            }
        }

        /// <param name="tick">Now: events stay in tick order.</param>
        public void Close(List<DemoEvent> events, int tick)
        {
            if (_freezeEnd is null)
            {
                return;
            }

            foreach (var (steamId, p) in _players.OrderBy(p => p.Key))
            {
                events.Add(new PlayerEconomyEvent(tick, steamId, p.Team, p.Value, p.Money, p.Armor, p.Helmet, p.Kit));
            }

            _players.Clear();
            _freezeEnd = null;
        }
    }

    /// <summary>
    /// Aim punch (pitch, yaw) at the given game time. The pawn networks the punch and its velocity only when a shot
    /// changes them (the "predictable base", stamped in half ticks); the game evolves them from there, so do the same.
    /// </summary>
    private static Vector2 AimPunchAt(CCSPlayerPawn pawn, float seconds)
    {
        if (pawn.AimPunchServices is not { } punch)
        {
            return Vector2.Zero;
        }

        var baseSeconds = (punch.PredictableBaseTick.Value + punch.PredictableBaseTickInterpAmount) / (2f * CsDemoParser.TickRate);
        return Recoil.Evolve(
            new Vector2(FloatField(punch.PredictableBaseAngle.Pitch), FloatField(punch.PredictableBaseAngle.Yaw)),
            new Vector2(FloatField(punch.PredictableBaseAngleVel.Pitch), FloatField(punch.PredictableBaseAngleVel.Yaw)),
            seconds - baseSeconds);
    }

    /// <summary>
    /// DemoFile.Net 0.45 decodes the aim punch angles as 32-bit quantized angles (raw / 2^32 * 360), but they hold plain
    /// floats. This recovers the float from its bits, to about 15 bits of mantissa. RecoilDemoTests fails if a newer
    /// parser version decodes them properly and this becomes wrong.
    /// </summary>
    private static float FloatField(float decoded) =>
        BitConverter.UInt32BitsToSingle((uint)((long)Math.Round(decoded / 360.0 * 4294967296.0) & 0xFFFFFFFF));

    /// <summary>
    /// The target pawn's spotted mask has bit <c>slot</c> set for each observer that spots it,
    /// where slot is the observer controller's entity index minus one.
    /// </summary>
    private static ulong SpottedBy(CCSPlayerPawn pawn, ReadOnlySpan<int> localBySlot)
    {
        var mask = pawn.EntitySpottedState.SpottedByMask;
        ulong result = 0;
        for (var word = 0; word < mask.Length; word++)
        {
            var bits = mask[word];
            while (bits != 0)
            {
                var bit = BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                var slot = word * 32 + bit;
                if (slot < localBySlot.Length && localBySlot[slot] is >= 0 and < 64 and var local)
                {
                    result |= 1UL << local;
                }
            }
        }

        return result;
    }
}
