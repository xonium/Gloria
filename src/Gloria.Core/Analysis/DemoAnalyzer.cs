using Gloria.Core.Classification;
using Gloria.Core.Encounters;
using Gloria.Core.Ingestion;
using Gloria.Core.Metrics;
using Gloria.Core.Sprays;

namespace Gloria.Core.Analysis;

/// <summary>One encounter with everything computed from it.</summary>
public sealed record AnalyzedEncounter(
    Encounter Encounter,
    EncounterMetrics Metrics,
    EncounterFeatures Features,
    OutcomeLabels Labels);

/// <param name="Sprays">Every player's sprays with full-auto guns, per bullet position.</param>
/// <param name="HitGroups">Every player's shots and hits per gun and body part.</param>
public sealed record DemoAnalysis(
    ParsedDemo Demo,
    IReadOnlyList<AnalyzedEncounter> Encounters,
    SegmentationResult Segmentation,
    IReadOnlyList<SprayBulletStats> Sprays,
    IReadOnlyList<HitGroupStats> HitGroups);

/// <summary>Runs segmentation, metrics, features and outcome labels for every player of a parsed demo.</summary>
public sealed class DemoAnalyzer(
    EncounterSegmenter? segmenter = null,
    IAimMetricsCalculator? metrics = null,
    IEncounterFeatureExtractor? features = null,
    OutcomeLabeler? labeler = null)
{
    private readonly EncounterSegmenter _segmenter = segmenter ?? new EncounterSegmenter();
    private readonly IAimMetricsCalculator _metrics = metrics ?? new AimMetricsCalculator();
    private readonly IEncounterFeatureExtractor _features = features ?? new EncounterFeatureExtractor();
    private readonly OutcomeLabeler _labeler = labeler ?? new OutcomeLabeler();

    /// <summary>
    /// Changes whenever a stage that the encounters and their features depend on changes, so cached analysis output
    /// can be invalidated. What only stored demos depend on (sprays, hit groups, traces, scoreboard numbers, round replays) is
    /// versioned in the importer's key, so changing it leaves the trainer's cached features valid.
    /// <list type="bullet">
    /// <item>s, the segmenter: also covers <see cref="ShotAttribution"/> and the visibility sources.</item>
    /// <item>m, the metrics: also covers <see cref="BodyModel"/>, <see cref="Recoil"/> and the weapon table.</item>
    /// <item>f, the feature schema: also covers <see cref="EncounterFeatureExtractor"/> and the rule labels.</item>
    /// <item>l, the outcome labels.</item>
    /// </list>
    /// <c>AnalysisFingerprintTests</c> fails when the output changes without one of them changing.
    /// </summary>
    public string VersionKey =>
        $"s{_segmenter.Version}-m{_metrics.Version}-f{EncounterFeatures.SchemaVersion}-l{_labeler.Version}";

    /// <summary><see cref="VersionKey"/> with the parser's version in front, for results that also depend on what was parsed.</summary>
    public string VersionKeyFor(IDemoParser parser) => $"p{parser.Version}-{VersionKey}";

    public DemoAnalysis Analyze(ParsedDemo demo, CancellationToken cancellationToken = default)
    {
        var segmentation = _segmenter.SegmentAll(demo, cancellationToken);
        var analyzed = new List<AnalyzedEncounter>(segmentation.Encounters.Count);
        foreach (var encounter in segmentation.Encounters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_metrics.Calculate(demo, encounter) is not { } m)
                continue;

            analyzed.Add(new AnalyzedEncounter(
                encounter,
                m,
                _features.Extract(demo, encounter, m),
                _labeler.Label(demo, encounter, m)));
        }

        return new DemoAnalysis(demo, analyzed, segmentation, SprayAnalyzer.Compute(demo), HitGroupAnalyzer.Compute(demo));
    }
}
