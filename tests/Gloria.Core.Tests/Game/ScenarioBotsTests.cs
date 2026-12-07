using Gloria.Core.Game;
using Gloria.Core.Ingestion;

namespace Gloria.Core.Tests.Game;

public class ScenarioBotsTests
{
    [Fact]
    public void StandStill_KeepsTheBotsStopped()
    {
        var bots = new ScenarioBots(BotBehavior.StandStill, BotDifficulty.Hard);

        Assert.Contains("bot_stop 1", ScenarioCommands.Rules(Team.CounterTerrorist));
        Assert.Contains("mp_bot_ai_bt \"\"", ScenarioCommands.BeforeBots(bots, treeFile: null));
        Assert.Empty(ScenarioCommands.Release(bots, Team.Terrorist));
    }

    [Fact]
    public void HoldAndShoot_LoadsTheTreeBeforeTheBots_AndClearsItAfter()
    {
        var bots = new ScenarioBots(BotBehavior.HoldAndShoot, BotDifficulty.Expert);

        Assert.Equal(
            ["mp_bot_ai_bt_clear_cache", "mp_bot_ai_bt \"C:/Users/A B/Gloria.Data/bots/hold.kv3\""],
            ScenarioCommands.BeforeBots(bots, @"C:\Users\A B\Gloria.Data\bots\hold.kv3"));
        Assert.Equal(["mp_bot_ai_bt \"\""], ScenarioCommands.AfterBots());
    }

    [Fact]
    public void PlayFreely_UsesCs2sBotsAtTheDifficulty()
    {
        Assert.Equal(
            ["mp_bot_ai_bt \"\"", "sv_auto_adjust_bot_difficulty 0", "bot_difficulty 3"],
            ScenarioCommands.BeforeBots(new ScenarioBots(BotBehavior.PlayFreely, BotDifficulty.Expert), treeFile: null));
        Assert.Contains("bot_difficulty 0", ScenarioCommands.BeforeBots(new ScenarioBots(BotBehavior.PlayFreely, BotDifficulty.Easy), null));
    }

    [Fact]
    public void Release_LetsFightingBotsGo_AndKeepsTheKilledDead()
    {
        Assert.Equal(
            ["mp_respawn_on_death_t 0", "bot_stop 0"],
            ScenarioCommands.Release(new ScenarioBots(BotBehavior.HoldAndShoot, BotDifficulty.Normal), Team.Terrorist));
        Assert.Equal(
            ["mp_respawn_on_death_ct 0", "bot_stop 0"],
            ScenarioCommands.Release(new ScenarioBots(BotBehavior.PlayFreely, BotDifficulty.Normal), Team.CounterTerrorist));

        // The next scenario's rules let everyone respawn again before the bots are added.
        Assert.Contains("mp_respawn_on_death_t 1", ScenarioCommands.Rules(Team.CounterTerrorist));
    }

    [Fact]
    public void Files_PointTheTreeAtItsConfigAndVisionByAbsolutePath()
    {
        var files = BotBehaviorFiles.For(@"C:\Users\A B\Gloria.Data\bots", BotDifficulty.Normal);

        Assert.Equal(new[] { BotBehaviorFiles.TreeFile, BotBehaviorFiles.VisionFile, BotBehaviorFiles.ConfigFile }.Order(), files.Keys.Order());
        var tree = files[BotBehaviorFiles.TreeFile];
        Assert.Contains("config = \"C:/Users/A B/Gloria.Data/bots/config.kv3\"", tree);
        Assert.Contains("file = \"C:/Users/A B/Gloria.Data/bots/vision.kv3\"", tree);
        Assert.DoesNotContain("action_move_to", tree);
        Assert.DoesNotContain("action_combat_positioning", tree);
        Assert.Contains($"cutoff_distance = {BotBehaviorFiles.VisionRange}", files[BotBehaviorFiles.VisionFile]);
        Assert.All(files.Values, f => Assert.StartsWith("<!-- kv3 encoding:text", f));
    }

    [Theory]
    [InlineData(BotDifficulty.Easy, "0.5")]
    [InlineData(BotDifficulty.Normal, "0.4")]
    [InlineData(BotDifficulty.Hard, "0.25")]
    [InlineData(BotDifficulty.Expert, "0.12")]
    public void Config_GivesEveryLevelTheDifficultysValues(BotDifficulty difficulty, string reaction)
    {
        var config = BotBehaviorFiles.For("C:/bots", difficulty)[BotBehaviorFiles.ConfigFile];

        // Which of CS2's nine levels a bot gets isn't known, so all of them say the same.
        foreach (var level in new[] { "default", "low", "fair", "normal", "tough", "hard", "very_hard", "expert", "elite" })
            Assert.Contains($"\t{level} =", config);
        Assert.Equal(9, Count(config, $"reaction_time = {reaction}"));
        Assert.Equal(9, Count(config, "reaction_time ="));
        Assert.Equal(9, Count(config, "attack ="));
        Assert.Equal(reaction, BotBehaviorFiles.ReactionTime(difficulty).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Count(config, "{"), Count(config, "}"));
        Assert.Equal(Count(config, "["), Count(config, "]"));
    }

    private static int Count(string text, string part) =>
        (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;
}
