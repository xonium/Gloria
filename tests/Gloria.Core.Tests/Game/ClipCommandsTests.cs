using Gloria.Core.Game;

namespace Gloria.Core.Tests.Game;

public class ClipCommandsTests
{
    [Fact]
    public void DuelRange_AddsTheLeadAndTheTail()
    {
        Assert.Equal((6198 - 128, 6369 + 96), ClipCommands.DuelRange(6198, 6369, 64));
    }

    [Fact]
    public void DuelRange_LeavesRoomForTheSetupTickAtTheDemosStart()
    {
        var (start, end) = ClipCommands.DuelRange(100, 110, 64);
        Assert.Equal(DemoWatch.MinTick + 64, start);
        Assert.True(ClipCommands.SetupTick(start, 64) < start);
        Assert.True(end >= start + 64);
    }

    [Fact]
    public void MomentRange_StartsLikeWatchAndStaysInTheRound()
    {
        Assert.Equal((10000 - 128, 10000 - 128 + 640), ClipCommands.MomentRange(10000, 64, 5000, 20000));
        Assert.Equal((10000 - 128, 10200), ClipCommands.MomentRange(10000, 64, 5000, 10200));
        Assert.Equal(5000, ClipCommands.MomentRange(5050, 64, 5000, 20000).Start);
    }

    [Fact]
    public void SetupTick_IsASecondBefore()
    {
        Assert.Equal(6070 - 64, ClipCommands.SetupTick(6070, 64));
        Assert.Equal(DemoWatch.MinTick, ClipCommands.SetupTick(100, 64));
    }

    [Fact]
    public void Schedule_StartsAndEndsAtTheTicksThenPauses()
    {
        Assert.Equal(
            ["mirv_cmd clear", "mirv_cmd addAtTick 6070 mirv_streams record start", "mirv_cmd addAtTick 6465 mirv_streams record end", "mirv_cmd addAtTick 6466 demo_pause"],
            ClipCommands.Schedule(6070, 6465));
    }

    [Fact]
    public void Setup_WritesIntoTheFolderWithForwardSlashes()
    {
        var setup = ClipCommands.Setup(@"C:\Temp\Gloria\clip-1");
        Assert.Contains("mirv_streams record name \"C:/Temp/Gloria/clip-1\"", setup);
        Assert.Contains("mirv_streams record fps 60", setup);
        Assert.Contains("mirv_streams record startMovieWav 1", setup);
        Assert.Contains("mirv_streams settings add ffmpeg gloria \"-c:v libx264 -pix_fmt yuv420p -crf 18 {QUOTE}{AFX_STREAM_PATH}\\\\video.mp4{QUOTE}\"", setup);
        Assert.Equal("mirv_streams record screen enabled 1", setup[^1]);
    }

    [Fact]
    public void BeforeLoad_HidesThePlaybackBar()
    {
        Assert.Equal("demo_ui_mode 0", ClipCommands.BeforeLoad[0]);
    }

    [Fact]
    public void Look_Minimal_ShowsOnlyTheCrosshairAndKillFeed_WithThePlayerHighlighted()
    {
        var commands = ClipCommands.Look(ClipLook.Minimal, 76561197980894565);
        Assert.Contains("cl_draw_only_deathnotices 1", commands);
        Assert.Contains("cl_drawhud 1", commands);
        Assert.Contains("spec_show_xray 0", commands);
        Assert.Contains("mirv_deathmsg localPlayer x76561197980894565", commands);
        Assert.Contains("mirv_deathmsg localPlayer default", ClipCommands.Look(ClipLook.Minimal, null));
    }

    [Theory]
    [InlineData(ClipLook.Clean, "cl_drawhud 0", "cl_draw_only_deathnotices 0", "spec_show_xray 0")]
    [InlineData(ClipLook.SpectatorHud, "cl_drawhud 1", "cl_draw_only_deathnotices 0", "spec_show_xray 0")]
    [InlineData(ClipLook.SpectatorHudXray, "cl_drawhud 1", "cl_draw_only_deathnotices 0", "spec_show_xray 1")]
    public void Look_SetsTheHudAndXray(ClipLook look, string hud, string deathNotices, string xray)
    {
        var commands = ClipCommands.Look(look, null);
        Assert.Contains(hud, commands);
        Assert.Contains(deathNotices, commands);
        Assert.Contains(xray, commands);
    }

    [Fact]
    public void AfterClip_PutsTheHudAndTheUsersXrayBack()
    {
        Assert.Contains("cl_draw_only_deathnotices 0", ClipCommands.AfterClip(1));
        Assert.Contains("cl_drawhud 1", ClipCommands.AfterClip(1));
        Assert.Contains("spec_show_xray 1", ClipCommands.AfterClip(1));
        Assert.DoesNotContain(ClipCommands.AfterClip(null), c => c.StartsWith("spec_show_xray", StringComparison.Ordinal));
        Assert.Equal(1, ClipCommands.IntConvar(["> spec_show_xray", "  spec_show_xray = 1"], ClipCommands.XrayConvar));
        Assert.Null(ClipCommands.IntConvar(["spec_show_xray_other = 1"], ClipCommands.XrayConvar));
    }

    [Fact]
    public void HlaeArguments_StartCs2InsecureWithTheHook()
    {
        var args = ClipCommands.HlaeArguments(@"C:\tools\hlae", @"C:\Steam\cs2.exe", 1280, 720);
        Assert.Contains("-customLoader", args);
        Assert.Contains("-hookDllPath \"C:\\tools\\hlae\\x64\\AfxHookSource2.dll\"", args);
        Assert.Contains("-programPath \"C:\\Steam\\cs2.exe\"", args);
        Assert.Contains("-cmdLine \"-steam -insecure -novid -sw -w 1280 -h 720\"", args);
    }

    [Fact]
    public void ConsoleAnswers_AreRead()
    {
        Assert.True(ClipCommands.IsHlaeAnswer("  mirv_streams record [...] - Recording control."));
        Assert.False(ClipCommands.IsHlaeAnswer("Unknown command 'mirv_streams'!"));
        Assert.Equal(0, ClipCommands.DemoUiMode(["> demo_ui_mode", "demo_ui_mode = 0"]));
        Assert.Null(ClipCommands.DemoUiMode(["Unknown command"]));
        Assert.Equal(371, ClipCommands.FinishedFrames(
            "Finishing movie: movie/2026_12_05_18_14_48/advancedfx-802bb089.* [371 frames @ 60.000000 == 6.183333 seconds]"));
        Assert.Null(ClipCommands.FinishedFrames("Finishing recording ... "));
    }

    [Fact]
    public void MuxArguments_CopyTheVideoAndEncodeTheSound()
    {
        var args = ClipCommands.MuxArguments("v.mp4", "a.wav", "out.mp4");
        Assert.Equal(["-i", "v.mp4", "-i", "a.wav"], args.Skip(3).Take(4));
        Assert.Contains("-shortest", args);
        Assert.Equal("out.mp4", args[^1]);
        Assert.DoesNotContain("-i", ClipCommands.MuxArguments("v.mp4", null, "out.mp4").Skip(4));
    }

    [Fact]
    public void PartArguments_GiveASilentTakeASilentTrack()
    {
        var silent = ClipCommands.PartArguments("v.mp4", null, "01.mp4");
        Assert.Contains("anullsrc=r=48000:cl=stereo", silent);
        Assert.Equal(["-map", "0:v", "-map", "1:a"], silent.SkipWhile(a => a != "-map").Take(4));
        var sound = ClipCommands.PartArguments("v.mp4", "a.wav", "01.mp4");
        Assert.DoesNotContain("lavfi", sound);
        Assert.Equal(["-i", "v.mp4", "-i", "a.wav"], sound.Skip(3).Take(4));
        // Same streams either way, so the parts join without re-encoding.
        Assert.Equal(silent.SkipWhile(a => a != "-map"), sound.SkipWhile(a => a != "-map"));
    }

    [Fact]
    public void ConcatList_QuotesEveryPart()
    {
        Assert.Equal(
            "file 'C:/Temp/01.mp4'\nfile 'C:/Temp/it'\\''s/02.mp4'\n",
            ClipCommands.ConcatList([@"C:\Temp\01.mp4", @"C:\Temp\it's\02.mp4"]));
    }

    [Fact]
    public void ConcatArguments_CopyAndReportProgress()
    {
        var args = ClipCommands.ConcatArguments("list.txt", "out.mp4");
        Assert.Equal(["-f", "concat", "-safe", "0", "-i", "list.txt", "-c", "copy"], args.SkipWhile(a => a != "-f").Take(8));
        Assert.Contains("pipe:1", args);
        Assert.Equal("out.mp4", args[^1]);
        Assert.Equal(1.5, ClipCommands.ProgressSeconds("out_time_us=1500000"));
        Assert.Null(ClipCommands.ProgressSeconds("out_time=00:00:01.5"));
        Assert.Null(ClipCommands.ProgressSeconds("out_time_us=N/A"));
    }

    [Fact]
    public void FileName_IsSafeForWindows()
    {
        Assert.Equal("de_anubis r2 Xoni vs a b", ClipCommands.FileName("de_anubis r2 Xoni vs a:<b>"));
        Assert.Equal("clip", ClipCommands.FileName("??"));
        Assert.Equal(120, ClipCommands.FileName(new string('x', 300)).Length);
    }
}
