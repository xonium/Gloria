using System.Buffers.Binary;
using System.Text;

namespace Gloria.Core.Game;

/// <summary>
/// The packet format of CS2's VConsole socket (127.0.0.1:29000), which the game listens on whenever it runs.
/// Every packet starts with a 12-byte header: a 4-character type, a big-endian 16-bit version, the big-endian 32-bit
/// length of the whole packet (header included) and a 16-bit handle.
/// </summary>
public static class VConsole
{
    public const int Port = 29000;

    public const int HeaderSize = 12;

    /// <summary>
    /// The banners around the console history the game replays to a new client. A client that connects while the game
    /// is still starting gets neither.
    /// </summary>
    public const string BufferedMessages = "= VConsole Buffered Messages =";

    public const string EndOfBufferedMessages = "End VConsole Buffered Messages";

    private const ushort Version = 0x00D4;

    // A PRNT body: a channel id and 24 bytes of color and time fields, then the text, NUL-terminated.
    private const int PrintTextOffset = 28;

    /// <summary>A CMND packet that runs <paramref name="command"/> in the game's console.</summary>
    public static byte[] Command(string command)
    {
        var text = Encoding.UTF8.GetBytes(command);
        var packet = new byte[HeaderSize + text.Length + 1];
        "CMND"u8.CopyTo(packet);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(6), (uint)packet.Length);
        text.CopyTo(packet, HeaderSize);
        return packet;
    }

    /// <summary>Reads a header: the packet's type and the length of the body that follows it.</summary>
    public static (string Type, int BodyLength) ReadHeader(ReadOnlySpan<byte> header)
    {
        var type = Encoding.ASCII.GetString(header[..4]);
        var length = BinaryPrimitives.ReadUInt32BigEndian(header[6..10]);
        return (type, (int)Math.Max(0, length - HeaderSize));
    }

    /// <summary>The console line in a PRNT packet's body.</summary>
    public static string PrintText(ReadOnlySpan<byte> body) =>
        body.Length <= PrintTextOffset ? "" : Encoding.UTF8.GetString(body[PrintTextOffset..]).TrimEnd('\0', '\n', '\r');
}
