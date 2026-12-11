using System.Text.Json;
using Gloria.Core.Strategies;
using Microsoft.ML;
using Microsoft.ML.Data;

namespace Gloria.Ml.WinProbability;

/// <summary>One snapshot of a round for ML.NET. The label is whether the Terrorists won the round.</summary>
public sealed class WinStateRow
{
    public bool Label { get; set; }

    /// <summary>Every round weighs the same, however long it ran: 1 / its snapshots.</summary>
    public float Weight { get; set; } = 1;

    /// <summary>The demo, for leave-one-demo-out validation.</summary>
    public string Group { get; set; } = "";

    [VectorType(23)]
    public float[] Values { get; set; } = [];
}

/// <summary>What a saved model was trained on and how well it did on demos it hadn't seen.</summary>
public sealed record WinProbabilityManifest(
    int FormatVersion,
    int SchemaVersion,
    DateTimeOffset TrainedAt,
    int Rounds,
    int Demos,
    int Snapshots,
    double? Auc,
    double? Brier)
{
    public const int CurrentFormatVersion = 1;
}

/// <summary>A trained win-probability model.</summary>
public sealed class WinProbabilityModel : IWinProbability
{
    private readonly MLContext _ml = new();
    private readonly ITransformer _model;
    private readonly object _gate = new();

    public WinProbabilityModel(ITransformer model, WinProbabilityManifest manifest)
    {
        _model = model;
        Manifest = manifest;
    }

    public WinProbabilityManifest Manifest { get; }

    public IReadOnlyList<double> TerroristWin(IReadOnlyList<float[]> features)
    {
        if (features.Count == 0)
            return [];

        var rows = features.Select(f => new WinStateRow { Values = f }).ToList();
        lock (_gate)
        {
            var scored = _model.Transform(_ml.Data.LoadFromEnumerable(rows));
            return _ml.Data.CreateEnumerable<Scored>(scored, reuseRowObject: false).Select(s => (double)s.Probability).ToList();
        }
    }

    private sealed class Scored
    {
        public float Probability { get; set; }
    }

    public const string ManifestFileName = "manifest.json";
    private const string ModelFileName = "model.zip";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static bool Exists(string directory) => File.Exists(Path.Combine(directory, ManifestFileName));

    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        var schema = _ml.Data.LoadFromEnumerable(Array.Empty<WinStateRow>()).Schema;
        _ml.Model.Save(_model, schema, Path.Combine(directory, ModelFileName));
        // Written last, so a folder with a manifest always has its model.
        File.WriteAllText(Path.Combine(directory, ManifestFileName), JsonSerializer.Serialize(Manifest, Json));
    }

    /// <summary>The model in a folder, or null when there is none, it is unreadable or it was trained on other features.</summary>
    public static WinProbabilityModel? Load(string directory)
    {
        try
        {
            if (!Exists(directory))
                return null;
            var manifest = JsonSerializer.Deserialize<WinProbabilityManifest>(File.ReadAllText(Path.Combine(directory, ManifestFileName)), Json);
            if (manifest is null
                || manifest.FormatVersion != WinProbabilityManifest.CurrentFormatVersion
                || manifest.SchemaVersion != WinState.SchemaVersion)
                return null;

            var model = new MLContext().Model.Load(Path.Combine(directory, ModelFileName), out _);
            return new WinProbabilityModel(model, manifest);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
