using System.Numerics;
using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Data.Import;

namespace Gloria.Data.Tests;

public class RoundReplayCodecTests
{
    private static RoundReplay Sample()
    {
        const int count = 50;
        var x = Enumerable.Range(0, count).Select(i => -2000f + i * 13.4f).ToArray();
        var y = Enumerable.Range(0, count).Select(i => 1500f - i * 7f).ToArray();
        var z = Enumerable.Repeat(-160f, count).ToArray();
        // Yaw wraps through 0 and comes in negative, as the game stores it.
        var yaw = Enumerable.Range(0, count).Select(i => -170f + i * 9f).ToArray();
        var health = Enumerable.Range(0, count).Select(i => (byte)(i < 30 ? 100 : 0)).ToArray();
        var flags = Enumerable.Range(0, count)
            .Select(i => i < 30 ? ReplayFlags.Present | ReplayFlags.Alive | (i < 10 ? ReplayFlags.HasBomb : 0) : ReplayFlags.Present)
            .ToArray();
        var player = new ReplayPlayer(76561198000000001, Team.Terrorist, x, y, z, yaw, health, flags,
            [new TraceWeapon(100, "glock"), new TraceWeapon(140, "c4"), new TraceWeapon(220, "")]);
        var other = new ReplayPlayer(76561198000000002, Team.CounterTerrorist, new float[count], new float[count], new float[count],
            new float[count], new byte[count], new ReplayFlags[count], []);

        return new RoundReplay(64, 100, 1252, 4000, 4, count, [player, other],
            [new ReplayKill(220, player.SteamId, other.SteamId, "usp_silencer", true, new Vector3(-1598, 1290, -160))],
            [
                new ReplayUtility(GrenadeKind.Smoke, player.SteamId, new Vector3(1, 2, 3), 150, 1558, new Vector3(-900, 40, -100), 20),
                new ReplayUtility(GrenadeKind.Fire, null, new Vector3(-4, 5, -6), 160, 608),
            ],
            [
                new ReplayBomb(130, BombAction.Dropped, player.SteamId, new Vector3(10, 20, 30), null, false),
                new ReplayBomb(190, BombAction.Planted, player.SteamId, new Vector3(11, 21, 31), 'B', false),
                new ReplayBomb(200, BombAction.BeginDefuse, other.SteamId, null, 'B', true),
            ])
        {
            Reason = 7,
            Economy =
            [
                new ReplayEconomy(player.SteamId, 4750, 350, 100, true, false),
                new ReplayEconomy(other.SteamId, 5200, 16000, 97, true, true),
            ],
        };
    }

    [Fact]
    public void RoundTrip_KeepsEverything_ToAUnitAndATenthOfADegree()
    {
        var replay = Sample();
        var data = RoundReplayCodec.Encode(replay);
        var back = RoundReplayCodec.Decode(data);

        Assert.NotNull(back);
        Assert.Equal(
            (replay.TickRate, replay.StartTick, replay.FreezeEndTick, replay.EndTick, replay.SampleInterval, replay.SampleCount),
            (back.TickRate, back.StartTick, back.FreezeEndTick, back.EndTick, back.SampleInterval, back.SampleCount));

        for (var p = 0; p < replay.Players.Count; p++)
        {
            var a = replay.Players[p];
            var b = back.Players[p];
            Assert.Equal((a.SteamId, a.Team), (b.SteamId, b.Team));
            for (var i = 0; i < replay.SampleCount; i++)
            {
                Assert.InRange(b.X[i] - a.X[i], -0.5f, 0.5f);
                Assert.InRange(b.Y[i] - a.Y[i], -0.5f, 0.5f);
                Assert.Equal(a.Z[i], b.Z[i]);
                var yawError = Math.Abs(((b.Yaw[i] - a.Yaw[i]) % 360f + 540f) % 360f - 180f);
                Assert.True(yawError < 0.1f, $"Yaw {a.Yaw[i]} came back as {b.Yaw[i]}.");
            }

            Assert.Equal(a.Health, b.Health);
            Assert.Equal(a.Flags, b.Flags);
            Assert.Equal(a.Weapons, b.Weapons);
        }

        Assert.Equal(replay.Kills, back.Kills);
        Assert.Equal(replay.Utility, back.Utility);
        Assert.Equal(replay.Bomb, back.Bomb);
        Assert.Equal(replay.Reason, back.Reason);
        Assert.Equal(replay.Economy, back.Economy);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 99, 1, 2 })]
    public void Decode_ReturnsNull_ForNoDataOrAnUnknownFormat(byte[]? data) => Assert.Null(RoundReplayCodec.Decode(data));
}
