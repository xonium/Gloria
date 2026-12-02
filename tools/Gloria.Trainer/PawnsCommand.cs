using DemoFile;
using DemoFile.Game.Cs;

namespace Gloria.Trainer;

/// <summary>
/// Prints every player's pawn at the end of a demo, bots included: where it stands, where it looks, its health and
/// its weapons. The console has no command that prints another player's position, so a short demo recorded on a
/// practice server (<c>record x</c>, <c>stop</c>) is how a placement command is checked.
/// </summary>
public static class PawnsCommand
{
    public static async Task RunAsync(string path)
    {
        if (!File.Exists(path))
            throw new TrainerException($"No demo at {path}.");

        var parser = new CsDemoParser();
        await using var stream = File.OpenRead(path);
        await DemoFileReader.Create(parser, stream).ReadAllAsync(CancellationToken.None);

        Console.WriteLine($"tick {parser.CurrentDemoTick.Value}");
        foreach (var controller in parser.PlayersIncludingDisconnected)
        {
            if (controller.PlayerPawn is not { } pawn)
                continue;

            var weapons = string.Join(",", pawn.Weapons.Select(w => w.AttributeManager.Item.Name));
            Console.WriteLine(
                $"  {controller.PlayerName,-12} team {controller.CSTeamNum,-17} pawn {pawn.EntityIndex.Value,4} "
                + $"at {pawn.Origin.X:F1} {pawn.Origin.Y:F1} {pawn.Origin.Z:F1}  pitch {pawn.EyeAngles.Pitch:F1} yaw {pawn.EyeAngles.Yaw:F1} "
                + $"body yaw {pawn.Rotation.Yaw:F1}  hp {pawn.Health} armor {pawn.ArmorValue} duck {pawn.MovementServices?.DuckAmount ?? 0:F1} "
                + $"alive {pawn.IsAlive}  holds {pawn.ActiveWeapon?.AttributeManager.Item.Name}  has {weapons}");
        }
    }
}
