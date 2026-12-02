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
public sealed record DemoAnalysis(
    ParsedDemo Demo,
    IReadOnlyList<AnalyzedEncounter> Encounters,
    SegmentationResult Segmentation,
    IReadOnlyList<SprayBulletStats> Sprays);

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

    /// <summary>Changes whenever any stage changes, so cached analysis output can be invalidated.</summary>
    public string VersionKey =>
        $"s{_segmenter.Version}-m{_metrics.Version}-f{EncounterFeatures.SchemaVersion}-l{_labeler.Version}-r{SprayAnalyzer.Version}";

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

        return new DemoAnalysis(demo, analyzed, segmentation, SprayAnalyzer.Compute(demo));
    }
}
