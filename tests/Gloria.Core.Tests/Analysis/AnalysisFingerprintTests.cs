using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gloria.Core.Analysis;
using Gloria.Core.Classification;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Sprays;
using Gloria.Core.Tests.Fixtures;
using static Gloria.Core.Tests.Fixtures.Scenarios;

namespace Gloria.Core.Tests.Analysis;

/// <summary>
/// Stored results and cached features are only recomputed when a version changes. Much of the code they depend on
/// has no version of its own (shot attribution, the body model, recoil, the rule labels, the trace builder), so a
/// change there is easy to ship without a bump. This test notices: it fingerprints everything the analysis makes
/// of a few synthetic duels and compares it with the fingerprint recorded for the current versions.
/// </summary>
public class AnalysisFingerprintTests
{
    // Update both together, from the failure message, after bumping the version of what you changed.
    private const string RecordedVersions = "s4-m8-f3-l1-k1-g1-r1-t1-h1";
    private const string RecordedFingerprint = "B4AF177F264E7F4B";

    [Fact]
    public void TheAnalysisOutput_ChangesOnlyTogetherWithAVersion()
    {
        var versions = $"{new DemoAnalyzer().VersionKey}-k{PlayerMatchStats.Version}-g{RoundReplay.Version}-r{SprayAnalyzer.Version}-t{EncounterTraceBuilder.Version}-h{HitGroupAnalyzer.Version}";
        var fingerprint = Fingerprint(Demos().Select(Describe));

        if (versions == RecordedVersions)
        {
            Assert.True(
                fingerprint == RecordedFingerprint,
                $"The analysis output changed (fingerprint {fingerprint}) but no version did. Stored demos and cached features would "
                + "keep the old results. Bump the Version of the stage you changed (DemoAnalyzer.VersionKey lists what each covers), "
                + "then record the new versions and fingerprint in this test.");
        }
        else
        {
            Assert.Fail(
                $"The versions are now {versions}. Record them in this test, with the fingerprint {fingerprint}.");
        }
    }

    [Fact]
    public void TheScenarios_ExerciseEveryStage()
    {
        var all = Demos().Select(Describe).ToList();

        Assert.All(all, d => Assert.NotEmpty(d.Encounters));
        Assert.All(all.SelectMany(d => d.Encounters), e => Assert.NotNull(e.Trace));
        Assert.Contains(all.SelectMany(d => d.Encounters), e => e.Rules.Count > 0);
        Assert.Contains(all, d => d.Sprays.Count > 0);
        Assert.All(all, d => Assert.NotEmpty(d.HitGroups));
        Assert.Contains(all.SelectMany(d => d.Encounters), e => e.Analyzed.Metrics.BlindSeconds > 0);
        Assert.Contains(all.SelectMany(d => d.Encounters), e => e.Analyzed.Metrics.TrackingOnTarget is not null);
        Assert.All(all, d => Assert.NotEmpty(d.Stats));
        Assert.All(all, d => Assert.NotEmpty(d.Replays));
    }

    private static IEnumerable<ParsedDemo> Demos()
    {
        // A flick onto a standing opponent and a one-shot kill.
        yield return Duel()
            .AimPath(A, B, (100, 20), (110, 0))
            .Spotted(B, by: A, 100, 130)
            .Fire(112, A).Hurt(112, B, A, healthAfter: 0).Death(112, B, A, headshot: true)
            .Build(300);

        // An overshoot, a spray with a miss, return fire, and the player dying.
        yield return Duel()
            .AimPath(A, B, (200, 25), (212, -3), (220, 0))
            .AimPath(B, A, (200, 8), (230, 0))
            .Spotted(B, by: A, 200, 300)
            .Spotted(A, by: B, 205, 300)
            .Blind(190, A, B, 1.2f)
            .Fire(222, A, shotsFired: 1).Hurt(222, B, A, healthAfter: 73, hitGroup: 1)
            .Fire(228, A, shotsFired: 2)
            .Fire(234, A, shotsFired: 3).Hurt(234, B, A, healthAfter: 46)
            .Fire(236, B, "weapon_m4a1_silencer").Hurt(236, A, B, "m4a1", healthAfter: 67)
            .Fire(244, B, "weapon_m4a1_silencer").Hurt(244, A, B, "m4a1", healthAfter: 0).Death(244, A, B, "m4a1_silencer")
            .Build(400);

        // A slow, stepwise approach (corrections) ending in a disengage.
        yield return Duel()
            .AimPath(A, B, (300, 12), (310, 8), (322, 8), (330, 4), (342, 4), (350, 1))
            .Spotted(B, by: A, 290, 360)
            .Fire(352, A).Hurt(352, B, A, healthAfter: 73)
            .Build(700);

        // A spray at an opponent strafing across the view, trailing them a little.
        var strafe = Duel().Strafe(400, 250, lead: -0.5f).Spotted(B, by: A, 400, 500);
        for (var i = 0; i < 6; i++)
            strafe.Fire(410 + i * 6, A, shotsFired: i + 1);
        yield return strafe.Hurt(410, B, A, healthAfter: 73).Build(700);
    }

    private static Description Describe(ParsedDemo demo)
    {
        var analysis = new DemoAnalyzer().Analyze(demo, TestContext.Current.CancellationToken);
        return new Description(
            [.. analysis.Encounters.Select(e => new EncounterDescription(
                e,
                [.. RuleBasedAimLabeler.Label(e.Features).Order()],
                EncounterTraceBuilder.Build(demo, e.Encounter)))],
            (analysis.Segmentation.DroppedWithoutShots, analysis.Segmentation.DroppedDeathsWithoutShots, analysis.Segmentation.DroppedUnseen),
            analysis.Sprays,
            analysis.HitGroups,
            [.. PlayerMatchStats.Compute(demo).OrderBy(s => s.Key)],
            [.. demo.Rounds.Select(r => RoundReplayBuilder.Build(demo, r))]);
    }

    private static string Fingerprint(IEnumerable<Description> descriptions)
    {
        var options = new JsonSerializerOptions { IncludeFields = true };
        options.Converters.Add(new RoundedSingle());
        options.Converters.Add(new RoundedDouble());
        var json = JsonSerializer.Serialize(descriptions, options);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];
    }

    private sealed record EncounterDescription(AnalyzedEncounter Analyzed, IReadOnlyList<AimCategory> Rules, EncounterTrace? Trace);

    private sealed record Description(
        IReadOnlyList<EncounterDescription> Encounters,
        (int WithoutShots, int DeathsWithoutShots, int Unseen) Dropped,
        IReadOnlyList<SprayBulletStats> Sprays,
        IReadOnlyList<HitGroupStats> HitGroups,
        IReadOnlyList<KeyValuePair<ulong, PlayerMatchStats>> Stats,
        IReadOnlyList<RoundReplay> Replays);

    // Two decimals: enough to notice a change in the analysis, not the last bits of a float.
    private sealed class RoundedSingle : JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options) => WriteRounded(writer, value);
    }

    private sealed class RoundedDouble : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) => WriteRounded(writer, value);
    }

    private static void WriteRounded(Utf8JsonWriter writer, double value)
    {
        if (double.IsFinite(value))
            writer.WriteNumberValue(Math.Round(value, 2) + 0.0);
        else
            writer.WriteStringValue(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
