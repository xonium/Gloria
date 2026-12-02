namespace Gloria.Data.Entities;

/// <summary>
/// Where one player's bullets with one gun landed in one demo (<c>Gloria.Core.Analysis.HitGroupAnalyzer</c>):
/// every shot in a live round, and the hits by body part.
/// </summary>
public sealed class HitGroupRecord
{
    public int DemoId { get; set; }

    public ulong SteamId { get; set; }

    /// <summary>Normalized weapon name.</summary>
    public string Weapon { get; set; } = "";

    public int Shots { get; set; }

    public int Head { get; set; }

    public int Body { get; set; }

    public int Limbs { get; set; }

    public DemoRecord? Demo { get; set; }
}
