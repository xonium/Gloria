namespace Gloria.Data.Entities;

/// <summary>
/// A round's map replay (<see cref="Import.RoundReplayCodec"/>), in its own table so loading rounds stays cheap.
/// Demos imported before replays existed have none.
/// </summary>
public sealed class RoundReplayRecord
{
    public int DemoId { get; set; }

    public int Number { get; set; }

    public byte[] Data { get; set; } = [];

    public RoundRecord? Round { get; set; }
}
