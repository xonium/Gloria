using System.Text;
using Gloria.Core.Game;

namespace Gloria.Core.Tests.Game;

public class DemoWatchTests
{
    [Fact]
    public void StartTick_StartsTwoSecondsEarly()
    {
        Assert.Equal(2122 - 128, DemoWatch.StartTick(2122, 64));
    }

    [Fact]
    public void StartTick_NeverBeforeTheFloorOrTheDemosFirstTicks()
    {
        Assert.Equal(5000, DemoWatch.StartTick(5050, 64, floor: 5000));
        Assert.Equal(DemoWatch.MinTick, DemoWatch.StartTick(40, 64));
    }

    [Fact]
    public void Seek_PausesBeforeJumping()
    {
        Assert.Equal(["demo_pause", "demo_gototick 1994"], DemoWatch.Seek(1994));
    }

    [Fact]
    public void Follow_QuotesTheName_WithoutQuotesOrSeparators()
    {
        Assert.Equal(["spec_mode 1", "spec_player \"Xoni\""], DemoWatch.Follow("Xoni"));
        Assert.Equal("spec_player \"a b quit\"", DemoWatch.Follow("a \"b\"; quit")[1]);
        Assert.Empty(DemoWatch.Follow(null));
        Assert.Empty(DemoWatch.Follow("\";"));
    }

    [Fact]
    public void PlayDemo_QuotesTheAbsolutePath()
    {
        Assert.Equal("playdemo \"C:\\demos\\a b.dem\"", DemoWatch.PlayDemo(@"C:\demos\a b.dem"));
    }

    [Fact]
    public void LogLines_AreRecognized()
    {
        Assert.True(DemoWatch.IsDemoStarted(@"Host activate: Playing Demo (C:\w\Gloria\_demos\x.dem)", @"c:\w\gloria\_demos\x.dem"));
        Assert.False(DemoWatch.IsDemoStarted(@"Host activate: Playing Demo (C:\other.dem)", @"C:\w\x.dem"));
        Assert.Equal(5000, DemoWatch.SkipFinishedTick("Demo Skipping finished at tick 5000"));
        Assert.Null(DemoWatch.SkipFinishedTick("Demo Skipping: skipping to demo tick 5000 (game tick 20416)"));
        Assert.True(DemoWatch.IsUiReady("ChangeGameUIState: CSGO_GAME_UI_STATE_INGAME -> CSGO_GAME_UI_STATE_MAINMENU"));
        Assert.False(DemoWatch.IsUiReady("ChangeGameUIState: CSGO_GAME_UI_STATE_MAINMENU -> CSGO_GAME_UI_STATE_LOADINGSCREEN"));
        Assert.Equal(@"C:\w\x.dem", DemoWatch.PlayingDemo(@"Demo contents for C:\w\x.dem:"));
        Assert.True(DemoWatch.IsMenuMapConnected("CL:  Connected to 'loopback:1'"));
    }

    [Fact]
    public void StateOf_TellsDemoMenuAndGameApart()
    {
        Assert.Equal(Cs2State.Demo, DemoWatch.StateOf(["Server:  Inactive", "Client:  Connected [DEMO] [last packet 26.013 sec ago]"]));
        Assert.Equal(Cs2State.Menu, DemoWatch.StateOf(
        [
            "Server:  Running [0.0.0.0:0]",
            "Client:  Connected [loopback:1] [last packet 0.027 sec ago]",
            "loaded spawngroup(  1)  : SV:  [1: <empty> | main lump | mapload]",
        ]));
        Assert.Equal(Cs2State.InGame, DemoWatch.StateOf(
        [
            "Server:  Running [0.0.0.0:27015]",
            "Client:  Connected [loopback:1] [last packet 0.010 sec ago]",
            "loaded spawngroup(  1)  : SV:  [1: de_mirage | main lump | mapload]",
        ]));
        Assert.Equal(Cs2State.InGame, DemoWatch.StateOf(["Server:  Inactive", "Client:  Connected [=[A:1:123:4567]:0]"]));
        Assert.Equal(Cs2State.Unknown, DemoWatch.StateOf([]));
    }

    [Fact]
    public void Command_FramesTheTextAfterAHeader()
    {
        var packet = VConsole.Command("echo hi");

        Assert.Equal("CMND", Encoding.ASCII.GetString(packet, 0, 4));
        var (type, bodyLength) = VConsole.ReadHeader(packet);
        Assert.Equal("CMND", type);
        Assert.Equal(packet.Length - VConsole.HeaderSize, bodyLength);
        Assert.Equal("echo hi\0", Encoding.UTF8.GetString(packet, VConsole.HeaderSize, bodyLength));
    }

    [Fact]
    public void ReadHeader_ReadsTheLengthOfAGameInfoPacket()
    {
        // The first bytes CS2 sent on connect: AINF, version 0x00D4, length 0xD7.
        byte[] header = [0x41, 0x49, 0x4E, 0x46, 0x00, 0xD4, 0x00, 0x00, 0x00, 0xD7, 0x00, 0x00];

        Assert.Equal(("AINF", 0xD7 - VConsole.HeaderSize), VConsole.ReadHeader(header));
    }

    [Fact]
    public void PrintText_SkipsTheFixedFields()
    {
        var body = new byte[28].Concat(Encoding.UTF8.GetBytes("GLORIA_HELLO\n\0")).ToArray();

        Assert.Equal("GLORIA_HELLO", VConsole.PrintText(body));
        Assert.Equal("", VConsole.PrintText(new byte[10]));
    }
}
