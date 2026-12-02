using Gloria.Core.Classification;

namespace Gloria.Ml.Tests;

public sealed class UserModelFolderTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("gloria-user-models-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Promote_SwitchesToTheNewVersionAndKeepsOnePrevious()
    {
        Assert.Null(UserModelFolder.ActiveDirectory(_root.FullName));
        var bundle = Train(seed: 1);

        var first = UserModelFolder.Promote(_root.FullName, bundle);
        var second = UserModelFolder.Promote(_root.FullName, bundle);
        var third = UserModelFolder.Promote(_root.FullName, bundle);

        Assert.Equal(third, UserModelFolder.ActiveDirectory(_root.FullName));
        Assert.False(Directory.Exists(first));
        Assert.True(Directory.Exists(second));
        Assert.IsType<MlAimClassifier>(AimClassifierFactory.Create(_root.FullName, Path.Combine(_root.FullName, "no-base")));
    }

    [Fact]
    public void ActiveDirectory_ReadsTheLayoutBeforeVersions()
    {
        AimModelStore.Save(Train(seed: 2), _root.FullName);

        Assert.Equal(_root.FullName, UserModelFolder.ActiveDirectory(_root.FullName));
    }

    [Fact]
    public void ActiveDirectory_IgnoresAPointerToAMissingFolder()
    {
        File.WriteAllText(Path.Combine(_root.FullName, UserModelFolder.CurrentFileName), "gone");

        Assert.Null(UserModelFolder.ActiveDirectory(_root.FullName));
    }

    [Fact]
    public void Agreement_CountsVerdictsTheClassifierShares()
    {
        var flagged = SyntheticEncounters.Neutral with { AngularErrorAtFirstShot = 6f };
        Assert.True(RuleBasedAimLabeler.IsFlagged(flagged, AimCategory.Hasty));
        Assert.False(RuleBasedAimLabeler.IsFlagged(SyntheticEncounters.Neutral, AimCategory.Hasty));

        var agreement = Agreement.Of(new RuleBasedAimClassifier(),
        [
            new CorrectedLabel(flagged, AimCategory.Hasty, true),
            new CorrectedLabel(SyntheticEncounters.Neutral, AimCategory.Hasty, true),
        ]);

        Assert.Equal(new Agreement(1, 2), agreement);
    }

    [Fact]
    public void HeldOutAgreement_ScoresEveryVerdictOnce_AndRewardsAModelThatLearnsThem()
    {
        // The user calls every first shot more than 2 degrees off hasty; the rules draw the line elsewhere.
        var encounters = SyntheticEncounters.Generate(600, seed: 3, demoCount: 12)
            .Select((e, i) => i % 2 == 0
                ? e with { Corrections = new Dictionary<AimCategory, bool> { [AimCategory.Hasty] = e.Features.AngularErrorAtFirstShot > 2f } }
                : e)
            .ToList();
        var options = new AimTrainingOptions { NumberOfTrees = 20 };

        var (retrained, rules) = HeldOutAgreement.Of(encounters, new RuleBasedAimClassifier(), options);

        Assert.Equal(300, retrained.Total);
        Assert.Equal(300, rules.Total);
        Assert.True(retrained.Agreed > rules.Agreed, $"Retrained agreed with {retrained}, the rules with {rules}.");
    }

    [Fact]
    public void HeldOutAgreement_SplitsByEncounter_WhenAllVerdictsAreInOneDemo()
    {
        var encounters = SyntheticEncounters.Generate(300, seed: 4, demoCount: 6)
            .Select(e => e.DemoHash == "demo000"
                ? e with { Corrections = new Dictionary<AimCategory, bool> { [AimCategory.Hasty] = true } }
                : e)
            .ToList();

        var (retrained, rules) = HeldOutAgreement.Of(encounters, new RuleBasedAimClassifier(), new AimTrainingOptions { NumberOfTrees = 5 });

        Assert.Equal(50, retrained.Total);
        Assert.Equal(50, rules.Total);
    }

    private static AimModelBundle Train(int seed) =>
        new AimModelTrainer(new AimTrainingOptions { NumberOfTrees = 5, Evaluation = EvaluationMode.HoldOut })
            .Train(SyntheticEncounters.Generate(400, seed));
}
