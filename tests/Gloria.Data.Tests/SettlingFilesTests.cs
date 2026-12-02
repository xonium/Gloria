using Gloria.Data.Import;

namespace Gloria.Data.Tests;

public class SettlingFilesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AFileSettles_OnceItsSizeHasStayedTheSameForTheQuietPeriod()
    {
        var files = new SettlingFiles(TimeSpan.FromSeconds(5));
        files.Saw("a.dem", Start);

        // First look records the size; the quiet period counts from there.
        Assert.Empty(files.Settled(Start.AddSeconds(1), _ => 100));
        Assert.Empty(files.Settled(Start.AddSeconds(4), _ => 100));
        Assert.Equal(["a.dem"], files.Settled(Start.AddSeconds(6), _ => 100));
        Assert.Equal(0, files.Count);
    }

    [Fact]
    public void AGrowingFile_KeepsWaiting()
    {
        var files = new SettlingFiles(TimeSpan.FromSeconds(5));
        files.Saw("a.dem", Start);

        for (var second = 1; second <= 20; second++)
            Assert.Empty(files.Settled(Start.AddSeconds(second), _ => second * 1000));

        Assert.Empty(files.Settled(Start.AddSeconds(22), _ => 20_000));
        Assert.Equal(["a.dem"], files.Settled(Start.AddSeconds(26), _ => 20_000));
    }

    [Fact]
    public void AFileThatIsGone_IsForgotten_AndAnEmptyOneWaits()
    {
        var files = new SettlingFiles(TimeSpan.FromSeconds(5));
        files.Saw("gone.dem", Start);
        files.Saw("empty.dem", Start);

        Assert.Empty(files.Settled(Start.AddSeconds(1), path => path == "gone.dem" ? null : 0));
        Assert.Empty(files.Settled(Start.AddSeconds(30), _ => 0));
        Assert.Equal(1, files.Count);
    }

    [Fact]
    public void SeeingTheFileAgain_StartsTheWaitOver()
    {
        var files = new SettlingFiles(TimeSpan.FromSeconds(5));
        files.Saw("a.dem", Start);
        files.Settled(Start.AddSeconds(1), _ => 100);

        files.Saw("A.DEM", Start.AddSeconds(4));

        Assert.Empty(files.Settled(Start.AddSeconds(6), _ => 100));
        // Paths differ only in case on Windows: it is the same file.
        Assert.Equal(["a.dem"], files.Settled(Start.AddSeconds(12), _ => 100));
    }
}
