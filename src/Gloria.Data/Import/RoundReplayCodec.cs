using System.IO.Compression;
using System.Numerics;
using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;

namespace Gloria.Data.Import;

/// <summary>
/// Compact binary form of a <see cref="RoundReplay"/> for the database. Series are stored per player as deltas from
/// the previous sample: positions in whole units, yaw in 1/65536 turns, so Brotli can squeeze the slow movement.
/// The first byte is the format; the rest is Brotli-compressed. Format 2 adds throw origins, the round end reason and
/// the players' buys; format 1 still decodes, without them.
/// </summary>
public static class RoundReplayCodec
{
    private const byte FormatVersion = 2;

    public static byte[] Encode(RoundReplay replay)
    {
        using var output = new MemoryStream();
        output.WriteByte(FormatVersion);
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new BinaryWriter(brotli))
        {
            writer.Write(replay.TickRate);
            writer.Write(replay.StartTick);
            writer.Write(replay.FreezeEndTick);
            writer.Write(replay.EndTick);
            writer.Write(replay.SampleInterval);
            writer.Write(replay.SampleCount);

            var names = replay.Players.SelectMany(p => p.Weapons.Select(w => w.Weapon))
                .Concat(replay.Kills.Select(k => k.Weapon))
                .Distinct()
                .ToList();
            writer.Write((short)names.Count);
            foreach (var name in names)
                writer.Write(name);

            writer.Write((byte)replay.Players.Count);
            foreach (var p in replay.Players)
            {
                writer.Write(p.SteamId);
                writer.Write((byte)p.Team);
                foreach (var series in new[] { p.X, p.Y, p.Z })
                {
                    short previous = 0;
                    foreach (var value in series)
                    {
                        var current = Whole(value);
                        writer.Write(unchecked((short)(current - previous)));
                        previous = current;
                    }
                }

                ushort previousYaw = 0;
                foreach (var yaw in p.Yaw)
                {
                    var current = Turns(yaw);
                    writer.Write(unchecked((ushort)(current - previousYaw)));
                    previousYaw = current;
                }

                writer.Write(p.Health);
                foreach (var flags in p.Flags)
                    writer.Write((byte)flags);

                writer.Write((short)p.Weapons.Count);
                foreach (var weapon in p.Weapons)
                {
                    writer.Write(weapon.Tick);
                    writer.Write((short)names.IndexOf(weapon.Weapon));
                }
            }

            writer.Write((short)replay.Kills.Count);
            foreach (var kill in replay.Kills)
            {
                writer.Write(kill.Tick);
                writer.Write(kill.Victim);
                writer.Write(kill.Attacker ?? 0);
                writer.Write((short)names.IndexOf(kill.Weapon));
                writer.Write(kill.Headshot);
                WritePosition(writer, kill.Position);
            }

            writer.Write((short)replay.Utility.Count);
            foreach (var u in replay.Utility)
            {
                writer.Write((byte)u.Kind);
                writer.Write(u.Thrower ?? 0);
                WritePosition(writer, u.Position);
                writer.Write(u.StartTick);
                writer.Write(u.EndTick);
                writer.Write(u.ThrowOrigin is not null);
                if (u.ThrowOrigin is { } origin)
                {
                    WritePosition(writer, origin);
                    writer.Write(u.ThrowTick ?? u.StartTick);
                }
            }

            writer.Write((short)replay.Bomb.Count);
            foreach (var b in replay.Bomb)
            {
                writer.Write(b.Tick);
                writer.Write((byte)b.Action);
                writer.Write(b.Player ?? 0);
                writer.Write(b.Position is not null);
                WritePosition(writer, b.Position ?? Vector3.Zero);
                writer.Write((byte)(b.Site ?? '\0'));
                writer.Write(b.HasKit);
            }

            writer.Write((byte)replay.Reason);
            writer.Write((byte)replay.Economy.Count);
            foreach (var e in replay.Economy)
            {
                writer.Write(e.SteamId);
                writer.Write((ushort)Math.Clamp(e.EquipmentValue, 0, ushort.MaxValue));
                writer.Write((ushort)Math.Clamp(e.Money, 0, ushort.MaxValue));
                writer.Write((byte)Math.Clamp(e.Armor, 0, 255));
                writer.Write((byte)((e.Helmet ? 1 : 0) | (e.Kit ? 2 : 0)));
            }
        }

        return output.ToArray();
    }

    /// <summary>Null for no data or an unknown format, e.g. one written by a newer build.</summary>
    public static RoundReplay? Decode(byte[]? data)
    {
        if (data is null || data.Length < 2 || data[0] is < 1 or > FormatVersion)
            return null;

        var format = data[0];
        using var brotli = new BrotliStream(new MemoryStream(data, 1, data.Length - 1), CompressionMode.Decompress);
        using var reader = new BinaryReader(brotli);
        var tickRate = reader.ReadInt32();
        var startTick = reader.ReadInt32();
        var freezeEndTick = reader.ReadInt32();
        var endTick = reader.ReadInt32();
        var interval = reader.ReadInt32();
        var count = reader.ReadInt32();

        var names = new string[reader.ReadInt16()];
        for (var i = 0; i < names.Length; i++)
            names[i] = reader.ReadString();
        string Name(short index) => index >= 0 && index < names.Length ? names[index] : "";

        var players = new ReplayPlayer[reader.ReadByte()];
        for (var i = 0; i < players.Length; i++)
        {
            var steamId = reader.ReadUInt64();
            var team = (Team)reader.ReadByte();
            float[] Deltas()
            {
                var values = new float[count];
                short current = 0;
                for (var s = 0; s < count; s++)
                {
                    current = unchecked((short)(current + reader.ReadInt16()));
                    values[s] = current;
                }

                return values;
            }

            var x = Deltas();
            var y = Deltas();
            var z = Deltas();
            var yaw = new float[count];
            ushort turns = 0;
            for (var s = 0; s < count; s++)
            {
                turns = unchecked((ushort)(turns + reader.ReadUInt16()));
                yaw[s] = turns * 360f / 65536f;
            }

            var health = reader.ReadBytes(count);
            var flags = new ReplayFlags[count];
            for (var s = 0; s < count; s++)
                flags[s] = (ReplayFlags)reader.ReadByte();

            var weapons = new TraceWeapon[reader.ReadInt16()];
            for (var w = 0; w < weapons.Length; w++)
                weapons[w] = new TraceWeapon(reader.ReadInt32(), Name(reader.ReadInt16()));

            players[i] = new ReplayPlayer(steamId, team, x, y, z, yaw, health, flags, weapons);
        }

        var kills = new ReplayKill[reader.ReadInt16()];
        for (var i = 0; i < kills.Length; i++)
        {
            var tick = reader.ReadInt32();
            var victim = reader.ReadUInt64();
            var attacker = reader.ReadUInt64();
            var weapon = Name(reader.ReadInt16());
            var headshot = reader.ReadBoolean();
            kills[i] = new ReplayKill(tick, victim, attacker == 0 ? null : attacker, weapon, headshot, ReadPosition(reader));
        }

        var utility = new ReplayUtility[reader.ReadInt16()];
        for (var i = 0; i < utility.Length; i++)
        {
            var kind = (GrenadeKind)reader.ReadByte();
            var thrower = reader.ReadUInt64();
            var position = ReadPosition(reader);
            var start = reader.ReadInt32();
            var end = reader.ReadInt32();
            Vector3? origin = null;
            int? thrownAt = null;
            if (format >= 2 && reader.ReadBoolean())
            {
                origin = ReadPosition(reader);
                thrownAt = reader.ReadInt32();
            }

            utility[i] = new ReplayUtility(kind, thrower == 0 ? null : thrower, position, start, end, origin, thrownAt);
        }

        var bomb = new ReplayBomb[reader.ReadInt16()];
        for (var i = 0; i < bomb.Length; i++)
        {
            var tick = reader.ReadInt32();
            var action = (BombAction)reader.ReadByte();
            var player = reader.ReadUInt64();
            var hasPosition = reader.ReadBoolean();
            var position = ReadPosition(reader);
            var site = (char)reader.ReadByte();
            var kit = reader.ReadBoolean();
            bomb[i] = new ReplayBomb(tick, action, player == 0 ? null : player, hasPosition ? position : null, site == '\0' ? null : site, kit);
        }

        var reason = 0;
        var economy = Array.Empty<ReplayEconomy>();
        if (format >= 2)
        {
            reason = reader.ReadByte();
            economy = new ReplayEconomy[reader.ReadByte()];
            for (var i = 0; i < economy.Length; i++)
            {
                var steamId = reader.ReadUInt64();
                var value = reader.ReadUInt16();
                var money = reader.ReadUInt16();
                var armor = reader.ReadByte();
                var bits = reader.ReadByte();
                economy[i] = new ReplayEconomy(steamId, value, money, armor, (bits & 1) != 0, (bits & 2) != 0);
            }
        }

        return new RoundReplay(tickRate, startTick, freezeEndTick, endTick, interval, count, players, kills, utility, bomb)
        {
            Reason = reason,
            Economy = economy,
        };
    }

    private static short Whole(float value) => (short)Math.Clamp(MathF.Round(value), short.MinValue, short.MaxValue);

    /// <summary>Yaw in 1/65536 turns, wrapped to [0, 360).</summary>
    private static ushort Turns(float yaw)
    {
        var degrees = yaw % 360f;
        if (degrees < 0)
            degrees += 360f;
        return unchecked((ushort)(int)MathF.Round(degrees / 360f * 65536f));
    }

    private static void WritePosition(BinaryWriter writer, Vector3 position)
    {
        writer.Write(Whole(position.X));
        writer.Write(Whole(position.Y));
        writer.Write(Whole(position.Z));
    }

    private static Vector3 ReadPosition(BinaryReader reader) => new(reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16());
}
