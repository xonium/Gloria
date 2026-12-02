using Gloria.Core.Classification;
using Gloria.Core.Ingestion;
using Gloria.Core.Tests.Fixtures;
using Gloria.Data.Import;
using Microsoft.EntityFrameworkCore;
using static Gloria.Core.Tests.Fixtures.Scenarios;

namespace Gloria.Data.Tests;

/// <summary>Importing a demo again under another analysis version: its older results stay until the new ones are stored.</summary>
public sealed class ReanalysisTests : IDisposable
{
    private readonly TestDatabase _db = new();
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"gloria-reanalysis-{Guid.NewGuid():N}.dem");

    public ReanalysisTests() => File.WriteAllText(_file, "not a real demo; the parser is a stand-in");

    public void Dispose()
    {
        _db.Dispose();
        File.Delete(_file);
    }

    [Fact]
    public async Task SameVersion_IsSkipped_AndAnotherVersionReplacesTheDemo()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await Importer(version: 1).ImportAsync(_file, cancellationToken: ct);
        var again = await Importer(version: 1).ImportAsync(_file, cancellationToken: ct);
        var newer = Importer(version: 2);

        Assert.Equal(ImportStage.Done, first.Outcome);
        Assert.True(first.Encounters > 0);
        Assert.Equal(ImportStage.Skipped, again.Outcome);
        Assert.Equal([_file], await newer.OutdatedPathsAsync(ct));

        var replaced = await newer.ImportAsync(_file, cancellationToken: ct);

        Assert.Equal(ImportStage.Done, replaced.Outcome);
        await using var db = _db.CreateDbContext();
        var demo = await db.Demos.SingleAsync(ct);
        Assert.Equal(newer.AnalysisVersionKey, demo.AnalysisVersionKey);
        Assert.NotEqual(first.DemoId, demo.Id);
        // The older demo's rows went with it.
        Assert.All(await db.Encounters.Select(e => e.DemoId).ToListAsync(ct), id => Assert.Equal(demo.Id, id));
        Assert.Equal(first.Encounters, await db.Encounters.CountAsync(ct));
        Assert.All(await db.Rounds.Select(r => r.DemoId).ToListAsync(ct), id => Assert.Equal(demo.Id, id));
        Assert.Empty(await newer.OutdatedPathsAsync(ct));
    }

    [Fact]
    public async Task AFailedReanalysis_KeepsTheOlderResults()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await Importer(version: 1).ImportAsync(_file, cancellationToken: ct);

        var failed = await Importer(version: 2, fail: true).ImportAsync(_file, cancellationToken: ct);

        Assert.Equal(ImportStage.Failed, failed.Outcome);
        await using var db = _db.CreateDbContext();
        var demo = await db.Demos.SingleAsync(ct);
        Assert.Equal(first.DemoId, demo.Id);
        Assert.Equal(first.Encounters, await db.Encounters.CountAsync(ct));
    }

    [Fact]
    public async Task ACancelledReanalysis_KeepsTheOlderResults()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await Importer(version: 1).ImportAsync(_file, cancellationToken: ct);
        using var cancelled = new CancellationTokenSource();
        var parser = new StubParser(2, fail: false) { OnParsed = cancelled.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DemoImporter(_db, parser, new RuleBasedAimClassifier()).ImportAsync(_file, cancellationToken: cancelled.Token));

        await using var db = _db.CreateDbContext();
        Assert.Equal(first.DemoId, (await db.Demos.SingleAsync(ct)).Id);
    }

    [Fact]
    public async Task OutdatedPaths_LeavesOutDemosWhoseFileIsGone()
    {
        var ct = TestContext.Current.CancellationToken;
        await Importer(version: 1).ImportAsync(_file, cancellationToken: ct);
        File.Delete(_file);

        Assert.Empty(await Importer(version: 2).OutdatedPathsAsync(ct));
    }

    private DemoImporter Importer(int version, bool fail = false) =>
        new(_db, new StubParser(version, fail), new RuleBasedAimClassifier());

    /// <summary>Returns the same synthetic duel whatever the file holds.</summary>
    private sealed class StubParser(int version, bool fail) : IDemoParser
    {
        public int Version => version;

        public Action? OnParsed { get; init; }

        public Task<ParsedDemo> ParseAsync(Stream demo, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            if (fail)
                throw new InvalidDataException("The demo ends early.");

            var parsed = Duel()
                .AimPath(A, B, (100, 20), (110, 0))
                .Spotted(B, by: A, 100, 130)
                .Fire(112, A).Hurt(112, B, A).Death(112, B, A)
                .Build(300);
            OnParsed?.Invoke();
            return Task.FromResult(parsed);
        }
    }
}
