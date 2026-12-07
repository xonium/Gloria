namespace Gloria.Core.Game;

/// <summary>What the opponents of a <see cref="Scenario"/> do once everyone is in place.</summary>
public enum BotBehavior
{
    /// <summary>They stand where they stood and never shoot (<c>bot_stop 1</c>).</summary>
    StandStill,

    /// <summary>
    /// They stay on their spots, turn to the player and shoot: Gloria's own behavior tree (<see cref="BotBehaviorFiles"/>),
    /// which has no node that moves the bot.
    /// </summary>
    HoldAndShoot,

    /// <summary>CS2's own bots: they fight from where they stood, then go where their goals take them.</summary>
    PlayFreely,
}

/// <summary>How well the bots aim. For <see cref="BotBehavior.HoldAndShoot"/> it is Gloria's config, else <c>bot_difficulty</c>.</summary>
public enum BotDifficulty
{
    Easy,
    Normal,
    Hard,
    Expert,
}

/// <summary>The bot options of a scenario, chosen in its options before it is set up.</summary>
public sealed record ScenarioBots(BotBehavior Behavior, BotDifficulty Difficulty)
{
    public static ScenarioBots Default { get; } = new(BotBehavior.StandStill, BotDifficulty.Normal);

    public bool FightBack => Behavior != BotBehavior.StandStill;
}
