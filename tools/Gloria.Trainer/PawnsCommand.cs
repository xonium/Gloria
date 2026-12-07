using DemoFile;
using DemoFile.Game.Cs;

namespace Gloria.Trainer;

/// <summary>
/// Prints every player's pawn at the end of a demo, bots included: where it stands, where it looks, its health and
/// its weapons. The console has no command that prints another player's position, so a short demo recorded on a
/// practice server (SourceTV's <c>tv_record x</c>, <c>tv_stoprecord</c>) is how a placement command is checked.
/// Given an interval in ticks, it also prints every pawn that often, and each shot, hit and death as it happens, so
/// a test shows whether a bot moved, when it turned and when it fired.
/// </summary>
public static class PawnsCommand
{
    public static async Task RunAsync(string path, int? every = null)
    {
        if (!File.Exists(path))
            throw new TrainerException($"No demo at {path}.");

        var parser = new CsDemoParser();
        if (every is { } interval)
        {
            parser.Source1GameEvents.WeaponFire += e =>
                Console.WriteLine($"tick {parser.CurrentDemoTick.Value,6}  fire   {e.Player?.PlayerName} {e.Weapon}");
            parser.Source1GameEvents.PlayerHurt += e =>
                Console.WriteLine($"tick {parser.CurrentDemoTick.Value,6}  hurt   {e.Player?.PlayerName} by {e.Attacker?.PlayerName} {e.DmgHealth} hp, {e.Health} left, hitgroup {e.Hitgroup}");
            parser.Source1GameEvents.PlayerDeath += e =>
                Console.WriteLine($"tick {parser.CurrentDemoTick.Value,6}  death  {e.Player?.PlayerName} by {e.Attacker?.PlayerName}");
            var last = int.MinValue;
            parser.OnCommandFinishPersistent = () =>
            {
                var tick = parser.CurrentDemoTick.Value;
                if (tick - last < interval)
                    return;

                last = tick;
                Console.WriteLine($"tick {tick}");
                Print(parser);
            };
        }

        await using var stream = File.OpenRead(path);
        await DemoFileReader.Create(parser, stream).ReadAllAsync(CancellationToken.None);

        Console.WriteLine($"tick {parser.CurrentDemoTick.Value} (end)");
        Print(parser);
    }

    private static void Print(CsDemoParser parser)
    {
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
